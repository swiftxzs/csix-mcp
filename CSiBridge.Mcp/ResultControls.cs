using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;
using Row = System.Collections.Generic.Dictionary<string,object?>;

namespace CSiBridge.Mcp;

internal static class ResultControls
{
    static readonly Dictionary<string,string[]> Components = new()
    {
        ["FrameForce"] = ["P","V2","V3","T","M2","M3"],
        ["JointDispl"] = ["U1","U2","U3","R1","R2","R3"],
        ["JointReact"] = ["F1","F2","F3","M1","M2","M3"]
    };

    internal static void Register(McpServer server, CsiBridgeCom com)
    {
        foreach (string name in new[] { "get_force_envelope", "get_critical_results" })
        {
            bool frames = name == "get_force_envelope";
            var props = new Dictionary<string,JsonObject>
            {
                ["name"] = Str("Group or object name", null, "All"),
                ["scope"] = Str("CSI selection scope", ["Group","Object"], "Group"),
                ["cases"] = ArrayOf("string", "Explicit case names"),
                ["combos"] = ArrayOf("string", "Explicit combination names"),
                ["components"] = ArrayOf("string", "Exact component names, defaults to all force or displacement components"),
                ["tie_tolerance"] = Num("Absolute tolerance in current units. Use one component for nonzero tolerance.", 0),
                ["per_object"] = Bool("Group by CSI object ID", frames)
            };
            if (!frames) props["function"] = Str("CSI result function", Components.Keys.ToArray(), "FrameForce");
            server.AddTool(new McpToolDef
            {
                Name = name, Toolset = "results", ReadOnly = true, Idempotent = true,
                Description = "Signed extremes with all tied source rows, station and step. Uses native component axes and present units. Select cases or combos.",
                InputSchema = SchemaBuilder.Object(props),
                Handler = a => com.Sta.RunAsync<object?>(() =>
                {
                    List<string> Values(string key) => a[key]?.AsArray().Select(x => (string)x!).ToList() ?? [];
                    var cases = Values("cases");
                    var combos = Values("combos");
                    if (cases.Count + combos.Count == 0) throw new ArgumentException("Select cases or combos");
                    if (!com.IsModelLocked() || com.AnalyzedRevision is long revision && revision != com.ModelRevision)
                        throw new CsiError("Run analysis after changes.", CsiErrorCode.ANALYSIS_FAILED);
                    var fn = frames ? "FrameForce" : (string?)a["function"] ?? "FrameForce";
                    var fields = Values("components");
                    if (!Components.TryGetValue(fn, out var available) || fields.Except(available).Any() ||
                        fields.Count != fields.Distinct().Count()) throw new ArgumentException("Unknown or repeated component");
                    if (fields.Count == 0) fields.AddRange(available);
                    using var selection = OutputSelection.Use(com, cases, combos);
                    var output = com.Checked("Results." + fn, new object[] { (string?)a["name"] ?? "All",
                        (string?)a["scope"] == "Object" ? 0 : 2 }).Outputs;
                    var rows = CsiBridgeCom.RowsFromColumns(output, CsiBridgeCom.CountKey(output));
                    var missing = cases.Concat(combos).Except(rows.Select(r => (string)r["LoadCase"]!), StringComparer.OrdinalIgnoreCase).ToArray();
                    if (missing.Length > 0) throw new CsiError("No output for " + string.Join(", ", missing), CsiErrorCode.VERIFICATION_FAILED);
                    return new { function = fn, cases, combos, scope=(string?)a["scope"]??"Group", name=(string?)a["name"]??"All", provenance = com.BuildProvenance(), units = com.GetPresentUnitsName(),
                        axis = fn == "FrameForce" ? "frame local" : "joint local", row_count = rows.Count,
                        controls = Envelope(rows, fields, (bool?)a["per_object"] ?? frames, (double?)a["tie_tolerance"] ?? 0) };
                })
            });
        }
    }

    internal record Control(string Scope, string Field, string Extreme, double Value, int[] SourceRows, Row[] Rows);
    internal static List<Control> Envelope(List<Row> rows, List<string> fields, bool perObject, double tolerance)
    {
        if (rows.Count == 0 || fields.Count == 0 || tolerance < 0 || !double.IsFinite(tolerance) ||
            tolerance > 0 && fields.Count != 1) throw new ArgumentException("Specify valid rows, fields and tolerance");
        var result = new List<Control>();
        foreach (var group in rows.Select((row,index) => (row,index)).GroupBy(x =>
            perObject ? x.row.GetValueOrDefault("Obj")?.ToString() ?? throw new InvalidDataException("Missing object") : "all"))
        foreach (var field in fields)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var values = group.Select(x => (x.index, value: StructuralTools.Coordinate(x.row.GetValueOrDefault(field)))).ToArray();
            void Add(string kind, double target)
            {
                var ids = values.Where(x => Math.Abs(x.value-target) <= tolerance).Select(x => x.index).ToArray();
                result.Add(new(group.Key, field, kind, target, ids.Select(i => i+1).ToArray(), ids.Select(i => rows[i]).ToArray()));
            }
            Add("min",values.Min(x => x.value));
            Add("max",values.Max(x => x.value));
        }
        return result;
    }
}
