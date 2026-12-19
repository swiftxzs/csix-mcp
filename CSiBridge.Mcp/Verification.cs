using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class Verification
{
    internal static Dictionary<string, int> Cases(Dictionary<string, object?> outputs)
    {
        var names = CsiBridgeCom.Pick(outputs, "name") as List<object?> ?? [];
        var statuses = CsiBridgeCom.Pick(outputs, "status") as List<object?> ?? [];
        if (names.Count != statuses.Count || names.Count != Convert.ToInt32(CsiBridgeCom.Pick(outputs, "number") ?? names.Count))
            throw new CsiError("Inconsistent case status dimensions", CsiErrorCode.VERIFICATION_FAILED);
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i]?.ToString() ?? "";
            int code = Convert.ToInt32(statuses[i]);
            if (string.IsNullOrWhiteSpace(name) || code is < 1 or > 4 || !result.TryAdd(name, code))
                throw new CsiError("Invalid or duplicate case status", CsiErrorCode.VERIFICATION_FAILED);
        }
        return result;
    }

    internal static void RequireFinished(Dictionary<string, int> statuses, IEnumerable<string> requested)
    {
        var cases = requested.ToArray();
        if (cases.Length == 0 || cases.Any(c => statuses.GetValueOrDefault(c) != 4))
            throw new CsiError("No cases selected or requested cases missing or incomplete", CsiErrorCode.ANALYSIS_FAILED);
    }

    internal static void Compare(double value, double expected, double tolerance)
    {
        if (!double.IsFinite(value) || !double.IsFinite(expected) || !double.IsFinite(tolerance) || tolerance < 0 ||
            Math.Abs(value - expected) > tolerance)
            throw new CsiError("Result outside the specified absolute tolerance", CsiErrorCode.VERIFICATION_FAILED);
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
                ["references"] = ArrayOf("object", "Each {case,column,expected,tolerance} uses absolute tolerance"),
                ["units"] = Str("Required for references")
            }),
            Handler = a => com.Sta.RunAsync<object?>(() =>
            {
                var statuses = Cases(com.Checked("Analyze.GetCaseStatus").Outputs);
                var requested = a["cases"]?.AsArray().Select(x => (string)x!).ToArray() ?? statuses.Keys.ToArray();
                RequireFinished(statuses, requested);
                var provenance = com.BuildProvenance();
                if (a["references"] != null && ((string?)a["units"] is not string units || units != (string?)provenance["present_units"]))
                    throw new CsiError("Specify matching result units", CsiErrorCode.UNIT_MISMATCH);
                com.Checked("Results.Setup.DeselectAllCasesAndCombosForOutput");
                foreach (var c in requested)
                    com.Checked("Results.Setup.SetCaseSelectedForOutput", new Dictionary<string, object?> { ["Name"] = c });
                var data = com.Checked("Results.BaseReact").Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(data, CsiBridgeCom.CountKey(data));
                string Case(Dictionary<string, object?> row) => row.GetValueOrDefault("LoadCase")?.ToString() ?? "";
                if (requested.Except(rows.Select(Case), StringComparer.OrdinalIgnoreCase).Any() ||
                    rows.Any(row => !new[] { "FX", "FY", "FZ" }.Any(k => row.GetValueOrDefault(k) is double or int or long)))
                    throw new CsiError("Missing base reaction results", CsiErrorCode.VERIFICATION_FAILED);
                foreach (var r in a["references"]?.AsArray() ?? [])
                {
                    var match = rows.Where(row => string.Equals(Case(row), (string?)r!["case"], StringComparison.OrdinalIgnoreCase)).ToArray();
                    if ((string?)r!["column"] is not ("FX" or "FY" or "FZ" or "MX" or "MY" or "ParamMy" or "MZ"))
                        throw new ArgumentException("Specify a reaction force or moment column");
                    if (match.Length != 1 || match[0].GetValueOrDefault((string)r!["column"]!) is not IConvertible v ||
                        r["expected"] == null || r["tolerance"] == null)
                        throw new ArgumentException("Each reference needs one case row, numeric column, expected and tolerance");
                    Compare(Convert.ToDouble(v), (double)r["expected"]!, (double)r["tolerance"]!);
                }
                var current = com.BuildProvenance();
                if (!Equals(current["model_file"], provenance["model_file"]) || !Equals(current["present_units"], provenance["present_units"]))
                    throw new CsiError("Result source changed", CsiErrorCode.MODEL_CHANGED);
                provenance = current;
                return new { verified_cases = requested, reaction_rows = rows.Count, references_checked = a["references"]?.AsArray().Count ?? 0,
                    solver_warnings = "not checked", provenance, rows = (string?)a["detail"] == "full" ? rows : null };
            })
        });
    }
}
