using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class Verification
{
    internal static Dictionary<string, int> Cases(Dictionary<string, object?> outputs)
    {
        if (CsiBridgeCom.Pick(outputs, "name") is not List<object?> names ||
            CsiBridgeCom.Pick(outputs, "status") is not List<object?> statuses ||
            CsiBridgeCom.Pick(outputs, "number") is not int count || names.Count != count || statuses.Count != count)
            throw new CsiError("Inconsistent case status dimensions", CsiErrorCode.VERIFICATION_FAILED);
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] is not string name || string.IsNullOrWhiteSpace(name) ||
                statuses[i] is not int code || code is < 1 or > 4 || !result.TryAdd(name, code))
                throw new CsiError("Invalid or duplicate case status", CsiErrorCode.VERIFICATION_FAILED);
        }
        return result;
    }

    internal static Dictionary<string, bool> RunFlags(Dictionary<string, object?> outputs)
    {
        if (CsiBridgeCom.Pick(outputs, "name") is not List<object?> names ||
            CsiBridgeCom.Pick(outputs, "run") is not List<object?> flags ||
            CsiBridgeCom.Pick(outputs, "number") is not int count || count != names.Count || count != flags.Count)
            throw new CsiError("Invalid analysis run flag dimensions", CsiErrorCode.VERIFICATION_FAILED);
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
            if (names[i] is not string name || string.IsNullOrWhiteSpace(name) ||
                flags[i] is not bool enabled || !result.TryAdd(name, enabled))
                throw new CsiError("Invalid analysis run flags", CsiErrorCode.VERIFICATION_FAILED);
        return result;
    }

    internal static List<string> SelectCases(Dictionary<string, bool> flags, List<string>? requested)
    {
        var selected = requested?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected != null && (selected.Count != requested!.Count || selected.Any(c => !flags.ContainsKey(c))))
            throw new ArgumentException("Invalid analysis case selection.");
        var names = flags.Where(pair => selected?.Contains(pair.Key) ?? pair.Value).Select(pair => pair.Key).ToList();
        if (names.Count == 0) throw new ArgumentException("Select at least one analysis case.");
        return names;
    }

    internal static void RequireFinished(Dictionary<string, int> statuses, IEnumerable<string> requested)
    {
        var cases = requested.ToArray();
        if (cases.Length == 0 || cases.Any(c => statuses.GetValueOrDefault(c) != 4))
            throw new CsiError("No cases selected or requested cases missing or incomplete", CsiErrorCode.ANALYSIS_FAILED);
    }

    internal static void Compare(double value, double expected, double tolerance, string component = "Result")
    {
        if (!double.IsFinite(value) || !double.IsFinite(expected) || !double.IsFinite(tolerance) || tolerance < 0 ||
            Math.Abs(value - expected) > tolerance)
            throw new CsiError(FormattableString.Invariant(
                $"{component} outside the specified absolute tolerance. Expected {expected:R}, measured {value:R}, absolute error {Math.Abs(value - expected):R}, tolerance {tolerance:R}"),
                CsiErrorCode.VERIFICATION_FAILED);
    }

    private sealed record Reference(string Case, string Column, double Expected, double Tolerance, double Relative);

    private static string MomentKey(string key) => key == "ParamMy" ? "MY" : key;

    internal static void ValidateCases(JsonObject args)
    {
        if (args["cases"] is not JsonArray cases) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cases.Count == 0 || cases.Any(x => (string?)x is not string name ||
            string.IsNullOrWhiteSpace(name) || !seen.Add(name)))
            throw new ArgumentException("Specify unique nonblank cases or omit cases.");
    }

    internal static void ValidateVerification(JsonObject args)
    {
        ValidateCases(args);
        if (args.ContainsKey("units") && !CsiBridgeCom.Units.ContainsKey((string)args["units"]!))
            throw new ArgumentException("Unknown result units.");
        if (args["references"] is not JsonArray refs) return;
        if (refs.Count == 0 || args["units"] == null)
            throw new ArgumentException("Provide units and at least one reference.");
        var selected = args["cases"]?.AsArray().Select(x => (string)x!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in refs)
        {
            var r = ParseReference(entry);
            if (selected != null && !selected.Contains(r.Case))
                throw new ArgumentException("Reference case is outside the requested selection.");
            if (!seen.Add(r.Case + "|" + r.Column))
                throw new ArgumentException("Duplicate reference for the same case and component.");
        }
    }

    private static Reference ParseReference(JsonNode? entry)
    {
        if (entry is not JsonObject obj || obj.Count != (obj.ContainsKey("relative_tolerance") ? 5 : 4) ||
            obj["case"] is not JsonValue name || !name.TryGetValue<string>(out var c) || string.IsNullOrWhiteSpace(c) ||
            obj["column"] is not JsonValue column || !column.TryGetValue<string>(out var key) ||
            key is not ("FX" or "FY" or "FZ" or "MX" or "MY" or "ParamMy" or "MZ") ||
            obj["expected"] is not JsonValue expected || !expected.TryGetValue<double>(out var target) || !double.IsFinite(target) ||
            obj["tolerance"] is not JsonValue tolerance || !tolerance.TryGetValue<double>(out var limit) ||
            !double.IsFinite(limit) || limit < 0)
            throw new ArgumentException("Each reference requires case, reaction column, finite expected value and nonnegative absolute tolerance.");
        double relative = 0;
        if (obj.ContainsKey("relative_tolerance") &&
            (obj["relative_tolerance"] is not JsonValue val || !val.TryGetValue(out relative) || !double.IsFinite(relative) || relative < 0))
            throw new ArgumentException("Relative tolerance must be a nonnegative finite fraction.");
        return new(c, MomentKey(key), target, limit, relative);
    }

    internal static List<object> CheckReactions(List<Dictionary<string, object?>> rows, string[] requested, JsonArray? references)
    {
        var groups = new Dictionary<string, List<Dictionary<string, double>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in requested) groups.Add(c, []);
        foreach (var row in rows)
        {
            if (row.GetValueOrDefault("LoadCase") is not string name || !groups.TryGetValue(name, out var group))
                throw new CsiError("Unexpected case in base reactions", CsiErrorCode.VERIFICATION_FAILED);
            var values = new Dictionary<string, double>();
            foreach (var (key, raw) in row)
            {
                if (key is not ("FX" or "FY" or "FZ" or "MX" or "MY" or "ParamMy" or "MZ")) continue;
                if (raw is not (double or int or long) || !double.IsFinite(Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture)) ||
                    !values.TryAdd(MomentKey(key), Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture)))
                    throw new CsiError("Invalid or ambiguous reaction component", CsiErrorCode.VERIFICATION_FAILED);
            }
            if (!values.ContainsKey("FX") && !values.ContainsKey("FY") && !values.ContainsKey("FZ"))
                throw new CsiError("Missing base reaction forces", CsiErrorCode.VERIFICATION_FAILED);
            group.Add(values);
        }
        if (groups.Values.Any(group => group.Count == 0))
            throw new CsiError("Missing requested reaction case", CsiErrorCode.VERIFICATION_FAILED);

        var comparisons = new List<object>();
        foreach (var entry in references ?? [])
        {
            var r = ParseReference(entry);
            if (!groups.TryGetValue(r.Case, out var group) || group.Count != 1 ||
                !group[0].TryGetValue(r.Column, out double value))
                throw new CsiError("Reference needs exactly one result row and a matching component", CsiErrorCode.VERIFICATION_FAILED);
            var effective = Math.Max(r.Tolerance, Math.Abs(r.Expected) * r.Relative);
            Compare(value, r.Expected, effective, $"{r.Case} {r.Column}");
            comparisons.Add(new { @case = r.Case, column = r.Column, expected = r.Expected, actual = value,
                absolute_error = Math.Abs(value - r.Expected), tolerance = r.Tolerance, relative_tolerance = r.Relative, effective_tolerance = effective });
        }
        return comparisons;
    }

    internal static void Register(McpServer server, CsiBridgeCom com)
    {
        server.AddTool(new()
        {
            Name = "inspect_api", Toolset = "docs", ReadOnly = true, Idempotent = true,
            Description = "Resolve an installed signature and risk. Supply args to validate binding without executing CSI.",
            InputSchema = SchemaBuilder.Object(new() { ["path"] = Str("SapModel method"), ["args"] = Any("Object or positional array") }, ["path"]),
            Handler = a =>
            {
                var (lookup, role) = Capabilities.Inspect(com, a);
                return Task.FromResult<object?>(new
                {
                    product = com.ProductCfg.Key, source = com.ProductCfg.DllName,
                    version = System.Diagnostics.FileVersionInfo.GetVersionInfo(com.ApiAssembly!.Location).FileVersion,
                    method = string.Join(".", lookup.CanonicalParts), parameters = CsiBridgeCom.Describe(lookup.Method),
                    return_type = lookup.Method.ReturnType.Name, permission = role.ToString(),
                    classified_for_call = role != Access.Managed && lookup.Method.Name != "RunAnalysis", requires_checkpoint = role == Access.Destructive,
                    arguments_checked = a.ContainsKey("args"), runtime_verified = false
                });
            }
        });

        server.AddTool(new()
        {
            Name = "get_model_context", Toolset = "audit", ReadOnly = true, Idempotent = true,
            Description = "Product-aware model, materials, sections, load and case inventory with partial failure reporting.",
            InputSchema = SchemaBuilder.Object(new() { ["detail"] = Str("Counts or names", ["summary", "full"], "summary") }),
            Handler = a => com.Sta.RunAsync<object?>(() =>
            {
                if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
                var paths = new List<string> { "PropMaterial", "PropFrame", "LoadPatterns", "LoadCases", "RespCombo" };
                if (com.ProductCfg.IsEtabs) paths.Add("Story");
                if (com.ProductCfg.IsBridge)
                    paths.AddRange(new[] { "BridgeObject", "LayoutLine", "DeckSection", "Lane" }.Select(k => "BridgeModeler_1." + k));
                var data = new Dictionary<string, object?>();
                var unavailable = new List<string>();
                foreach (var p in paths)
                {
                    try
                    {
                        var names = Engineering.Names(com, p + ".GetNameList");
                        data[p] = (string?)a["detail"] == "full" ? names : names.Count;
                    }
                    catch when (!StaExecutor.Token.IsCancellationRequested) { unavailable.Add(p); }
                }
                return new { provenance = com.BuildProvenance(), data, unavailable, partial = unavailable.Count != 0 };
            })
        });

        server.AddTool(new()
        {
            Name = "verify_analysis", Toolset = "results", ReadOnly = true,
            Description = "Check case completion and finite base reactions. Optionally compare a single row per case with project reference forces and moments in current units.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["cases"] = ArrayOf("string", "Cases to verify, default all"),
                ["detail"] = Str("Include reaction rows", ["summary", "full"], "summary"),
                ["references"] = ArrayOf("object", "Each {case,column,expected,tolerance,relative_tolerance?} uses max(absolute tolerance, abs(expected) times relative fraction)"),
                ["units"] = Str("Required for references")
            }),
            Handler = a => com.Sta.RunAsync<object?>(() =>
            {
                var provenance = com.BuildProvenance();
                var statuses = Cases(com.Checked("Analyze.GetCaseStatus").Outputs);
                var selected = a["cases"]?.AsArray().Select(x => (string)x!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                RequireFinished(statuses, selected is null ? statuses.Keys : selected);
                var requested = statuses.Keys.Where(c => selected == null || selected.Contains(c)).ToArray();
                if (provenance["present_units"] is not string actualUnits ||
                    (a["units"] is JsonNode units && !string.Equals((string?)units, actualUnits, StringComparison.OrdinalIgnoreCase)))
                    throw new CsiError("Specify matching result units", CsiErrorCode.UNIT_MISMATCH);
                using var selection = OutputSelection.Use(com, requested.ToList(), null);
                var data = com.Checked("Results.BaseReact").Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(data, CsiBridgeCom.CountKey(data));
                var comparisons = CheckReactions(rows, requested, a["references"] as JsonArray);
                var current = com.BuildProvenance();
                if (new[] { "model_file", "model_session", "pid", "model_revision", "present_units", "model_locked" }
                    .Any(key => !Equals(current[key], provenance[key])))
                    throw new CsiError("Result source changed", CsiErrorCode.MODEL_CHANGED);
                provenance = current;
                return new { verified_cases = requested, reaction_rows = rows.Count, references_checked = comparisons.Count, comparisons,
                    solver_warnings = StructuralTools.SolverMessages(com), provenance, rows = (string?)a["detail"] == "full" ? rows : null };
            })
        });
    }
}
