using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

/// <summary>One read-only workflow with the same steps, outcomes and files for every product.</summary>
internal static class ModelReview
{
    // ok: checked with no finding. attention: findings to review. unsupported: not available here. failed: the check did not run.
    internal record Step(string Stage, string Tool, string Subject, string Outcome, string[] Notes, JsonNode? Data);

    internal static void Register(McpServer server, CsiBridgeCom com, string folder) => server.AddTool(new McpToolDef
    {
        Name = "review_model", Toolset = "reports", ReadOnly = true,
        Description = "Inspect, verify and export the open model in one read-only pass. Same stages for CSiBridge, SAP2000 and ETABS, with unsupported steps listed. " +
            "Writes HTML, Excel, PDF and JSON. Run analysis first and name finished cases to include results. Not a design verdict.",
        InputSchema = SchemaBuilder.Object(new()
        {
            ["cases"] = ArrayOf("string", "Finished static or modal cases to verify, up to 10"),
            ["references"] = ArrayOf("object", "Optional reference reactions, as in verify_analysis"),
            ["units"] = Str("Required with references")
        }),
        Handler = a => Run(server, com, a, folder)
    });

    static async Task<object?> Run(McpServer server, CsiBridgeCom com, JsonObject a, string folder)
    {
        var cases = a["cases"]?.AsArray().Select(x => (string)x!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (cases.Length > 10) throw new ArgumentException("Specify up to 10 cases");
        if (a["references"] is JsonArray { Count: > 0 } && (cases.Length == 0 || a["units"] == null))
            throw new ArgumentException("Specify cases and units with references");
        var before = await Identity(com);
        var bridges = com.ProductCfg.IsBridge
            ? await com.Sta.RunAsync(() => Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetNameList"))
            : [];
        var steps = new List<Step>();
        int completed = 0;
        double totalStages = PlannedStageCount(com.ProductCfg.IsBridge, com.ProductCfg.IsEtabs, cases.Length, bridges.Count);
        async Task Add(string stage, string tool, JsonObject args, Func<JsonNode, IEnumerable<string>> notes, string subject = "")
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            await McpServer.ReportProgressAsync(++completed, totalStages, $"{stage}: {tool}" + (string.IsNullOrEmpty(subject) ? "" : $" ({subject})"));
            if (!server.TryGetTool(tool, out _))
            {
                steps.Add(new(stage, tool, subject, "unsupported", ["Not available in this product or profile"], null));
                return;
            }
            try
            {
                var data = JsonSerializer.SerializeToNode(await server.InvokeToolInternalAsync(tool, args))!;
                var found = notes(data).ToArray();
                steps.Add(new(stage, tool, subject, found.Length == 0 ? "ok" : "attention", found, data));
            }
            catch (Exception e) when (!StaExecutor.Token.IsCancellationRequested && e is not CsiError { Code: CsiErrorCode.CONNECTION_LOST })
            {
                bool unsupported = e is NotSupportedException or CsiError { Code: CsiErrorCode.API_UNSUPPORTED };
                steps.Add(new(stage, tool, subject, unsupported ? "unsupported" : "failed", [McpServer.SafeMessage(e)], null));
            }
        }
        JsonArray Names() => new(cases.Select(c => (JsonNode?)c).ToArray());
        void Skip(string stage, string tool, string why) => steps.Add(new(stage, tool, "", "skipped", [why], null));

        await Add("inspect", "get_model_profile", new(), _ => []);
        await Add("inspect", "audit_structural_model", new(), Structure);
        await Add("inspect", "material_takeoff", new(), Quantities);
        if (cases.Length == 0)
        {
            Skip("verify", "verify_analysis", "No cases requested");
            Skip("results", "get_critical_results", "No cases requested");
        }
        else
        {
            var verify = new JsonObject { ["cases"] = Names(), ["detail"] = "full" };
            if (a["units"] != null) verify["units"] = a["units"]!.DeepClone();
            if (a["references"] != null) verify["references"] = a["references"]!.DeepClone();
            await Add("verify", "verify_analysis", verify, d => Flag(d["solver_warnings"]?["flagged_count"], "flagged solver messages"));
            await Add("results", "get_critical_results", new() { ["cases"] = Names() }, _ => []);
        }
        await Add("verify", "get_solver_diagnostics", new(), d => d["tables"]!.AsArray().SelectMany(t => Flag(t!["flagged_count"], "flagged rows in " + t["table"]))
            .Concat((bool?)d["partial"] == true ? ["Analysis messages are missing or incomplete"] : []));
        await Product(com, cases, bridges, Add, Skip);

        var after = await Identity(com);
        if (!JsonNode.DeepEquals(before, after))
            throw new CsiError("Model, units or analysis changed during the review", CsiErrorCode.MODEL_CHANGED);
        string? previewSvg = await com.Sta.RunAsync(() => StructuralTools.TryRenderSvgForReview(com));
        var rows = Rows(com.ProductCfg.DisplayName, before, cases, steps);
        var sheets = Sheets(com.ProductCfg.DisplayName, before, cases, steps);
        string dir = ReportFiles.Write(folder, "review", $"{com.ProductCfg.DisplayName} model review", rows, new
        {
            schema_version = 1, product = com.ProductCfg.Key, identity = before, cases, steps
        }, escapePdf: true, sheets: sheets, embeddedSvg: previewSvg);
        return new Dictionary<string, object?>
        {
            ["product"] = com.ProductCfg.Key, ["directory"] = dir,
            ["files"] = new[] { "html", "xlsx", "pdf", "json" }.Select(e => Path.Combine(dir, "review." + e)).ToArray(),
            ["outcomes"] = steps.GroupBy(s => s.Outcome).ToDictionary(g => g.Key, g => g.Count()),
            ["steps"] = steps.Select(s => new { s.Stage, s.Tool, s.Subject, s.Outcome, s.Notes }).ToArray(),
            ["identity"] = before,
            ["scope"] = "Completed checks and listed findings only. No design adequacy, stability or code compliance is implied."
        };
    }

    internal static int PlannedStageCount(bool isBridge, bool isEtabs, int caseCount, int bridgeCount) =>
        4 + (caseCount > 0 ? 2 : 0) + (isBridge ? Math.Min(bridgeCount, 10) : isEtabs ? caseCount * 2 : 1);

    delegate Task AddStep(string stage, string tool, JsonObject args, Func<JsonNode, IEnumerable<string>> notes, string subject = "");

    // Product tools keep their own engineering meaning. Nothing is mapped between products.
    static async Task Product(CsiBridgeCom com, string[] cases, List<string> bridges, AddStep add, Action<string, string, string> skip)
    {
        if (com.ProductCfg.IsBridge)
        {
            if (bridges.Count == 0) skip("product", "audit_bridge_demands", "No bridge objects");
            foreach (var name in bridges.Take(10)) await add("product", "audit_bridge_demands", new() { ["name"] = name }, Issues, name);
            if (bridges.Count > 10) skip("product", "audit_bridge_demands", $"{bridges.Count - 10} further bridge objects not checked");
        }
        else if (com.ProductCfg.IsEtabs)
        {
            if (cases.Length == 0) skip("product", "audit_story_results", "No cases requested");
            foreach (var name in cases)
                foreach (var direction in new[] { "X", "Y" })
                    await add("product", "audit_story_results", new() { ["case"] = name, ["direction"] = direction }, Issues, $"{name} {direction}");
        }
        else await add("product", "get_frame_design_results", new() { ["limit"] = 20 }, d => Issues(d).Concat(DesignRows(d) ? [] : ["No frame design results. Run design first if needed."]));
    }

    static async Task<JsonObject> Identity(CsiBridgeCom com) => await com.Sta.RunAsync(() =>
    {
        if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
        var info = com.BuildProvenance();
        info.Remove("extracted_at_utc");
        info["product_build"] = com.ProductBuild;
        return JsonSerializer.SerializeToNode(info)!.AsObject();
    });

    internal static bool DesignRows(JsonNode d) => d["tables"] is JsonArray tables && tables.Any(t => t?["rows"] is JsonArray { Count: > 0 });

    static IEnumerable<string> Flag(JsonNode? value, string label) => (int?)value is > 0 and var n ? [$"{n} {label}"] : [];

    internal static IEnumerable<string> Structure(JsonNode d)
    {
        var t = d["topology"];
        foreach (var (key, label) in new[] { ("isolated_count", "isolated joints"), ("coincident_count", "coincident joint candidates"),
            ("duplicate_count", "duplicate frames or areas"), ("degenerate_count", "degenerate objects") })
            foreach (var note in Flag(t?[key], label)) yield return note;
        if ((int?)t?["component_count"] is > 1 and var n) yield return $"{n} disconnected components";
        if (t?["unsupported_components"] is JsonArray { Count: > 0 } loose) yield return $"{loose.Count} components without a restrained joint";
        foreach (var note in Flag(d["combinations"]?["issue_count"], "combination issues")) yield return note;
    }

    internal static IEnumerable<string> Quantities(JsonNode d) => Flag(d["incomplete"], "frames without a weight estimate")
        .Concat(Flag(d["overlap_count"], "overlapping frame pairs"));

    internal static IEnumerable<string> Issues(JsonNode? d)
    {
        var found = new List<string>();
        void Walk(JsonNode? node)
        {
            if (node is JsonArray list) foreach (var item in list) Walk(item);
            if (node is not JsonObject map) return;
            foreach (var (key, value) in map)
                if (key is "issues" && value is JsonArray issues) found.AddRange(issues.Select(i => i is JsonValue ? i.ToString() : i?.ToJsonString() ?? ""));
                else Walk(value);
        }
        Walk(d);
        var unique = found.Where(x => x.Length > 0).Distinct().ToArray();
        return unique.Length <= 20 ? unique : [.. unique.Take(20), $"{unique.Length - 20} more in review.json"];
    }

    internal static List<string[]> Rows(string product, JsonObject identity, string[] cases, List<Step> steps)
    {
        string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString("G10", CultureInfo.InvariantCulture) : n?.ToString() ?? "-";
        List<string[]> rows = [["Model review", product], ["Outcomes", .. steps.GroupBy(s => s.Outcome).OrderBy(g => g.Key).Select(g => $"{g.Key} = {g.Count()}")],
            ["Listed checks only. Not a design verdict."]];
        foreach (var key in new[] { "model_file", "product_build", "present_units", "model_revision", "analysis_revision", "model_locked", "transport" })
            rows.Add([key.Replace('_', ' '), Text(identity[key])]);
        rows.Add(["cases", cases.Length == 0 ? "none" : string.Join(", ", cases)]);
        rows.Add(["Stage", "Check", "Subject", "Outcome", "Notes"]);
        foreach (var s in steps) rows.Add([s.Stage, s.Tool, s.Subject, s.Outcome, string.Join("; ", s.Notes)]);
        JsonNode? Data(string tool) => steps.FirstOrDefault(s => s.Tool == tool && s.Data != null)?.Data;
        if (Data("material_takeoff") is { } takeoff)
        {
            rows.Add(["Gross frame quantities by section", Text(takeoff["units"])]);
            string[] fields = ["material", "section", "count", "length", "known_volume", "known_weight", "missing_weight"];
            rows.Add(fields);
            foreach (var g in takeoff["by_section"]!.AsArray()) rows.Add([.. fields.Select(f => Text(g![f]))]);
            rows.Add(["Total length", Text(takeoff["totalLength"]), "Overlap excess", Text(takeoff["overlap_excess_length"]), "Net length", Text(takeoff["net_frame_length"])]);
        }
        if (Data("verify_analysis")?["rows"] is JsonArray { Count: > 0 } reactions)
        {
            rows.Add(["Base reactions", Text(identity["present_units"])]);
            var fields = reactions[0]!.AsObject().Select(p => p.Key).ToArray();
            rows.Add(fields);
            foreach (var r in reactions.Take(200)) rows.Add([.. fields.Select(f => Text(r![f]))]);
            if (reactions.Count > 200) rows.Add([$"{reactions.Count - 200} more rows in review.json"]);
        }
        if (Data("get_critical_results") is { } critical)
        {
            rows.Add(["Signed extremes", Text(critical["function"]), Text(critical["axis"]), Text(critical["units"])]);
            rows.Add(["Field", "Extreme", "Value", "Object", "Case", "Station", "Step"]);
            foreach (var c in critical["controls"]!.AsArray())
            {
                var source = c!["Rows"]?[0];
                rows.Add([Text(c["Field"]), Text(c["Extreme"]), Text(c["Value"]), Text(source?["Obj"]), Text(source?["LoadCase"]), Text(source?["ObjSta"]), Text(source?["StepNum"])]);
            }
        }
        return rows;
    }

    internal static Dictionary<string, List<string[]>> Sheets(string product, JsonObject identity, string[] cases, List<Step> steps)
    {
        string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString("G10", CultureInfo.InvariantCulture) : n?.ToString() ?? "-";
        JsonNode? Data(string tool) => steps.FirstOrDefault(s => s.Tool == tool && s.Data != null)?.Data;
        List<string[]> summary =
        [
            ["Model review", product],
            ["Outcomes", .. steps.GroupBy(s => s.Outcome).OrderBy(g => g.Key).Select(g => $"{g.Key} = {g.Count()}")],
            ["Listed checks only. Not a design verdict."]
        ];
        foreach (var key in new[] { "model_file", "product_build", "present_units", "model_revision", "analysis_revision", "model_locked", "transport" })
            summary.Add([key.Replace('_', ' '), Text(identity[key])]);
        summary.Add(["cases", cases.Length == 0 ? "none" : string.Join(", ", cases)]);
        summary.Add(["Stage", "Check", "Subject", "Outcome", "Notes"]);
        foreach (var s in steps) summary.Add([s.Stage, s.Tool, s.Subject, s.Outcome, string.Join("; ", s.Notes)]);
        var sheets = new Dictionary<string, List<string[]>> { ["Summary"] = summary };

        if (Data("material_takeoff") is { } takeoff)
        {
            var q = new List<string[]> { new[] { "Gross frame quantities by section", Text(takeoff["units"]) } };
            string[] fields = ["material", "section", "count", "length", "known_volume", "known_weight", "missing_weight"];
            q.Add(fields);
            foreach (var g in takeoff["by_section"]!.AsArray()) q.Add([.. fields.Select(f => Text(g![f]))]);
            q.Add(["Total length", Text(takeoff["totalLength"]), "Overlap excess", Text(takeoff["overlap_excess_length"]), "Net length", Text(takeoff["net_frame_length"])]);
            sheets["Quantities"] = q;
        }
        if (Data("verify_analysis")?["rows"] is JsonArray { Count: > 0 } reactions)
        {
            var rSheet = new List<string[]> { new[] { "Base reactions", Text(identity["present_units"]) } };
            var fields = reactions[0]!.AsObject().Select(p => p.Key).ToArray();
            rSheet.Add(fields);
            foreach (var r in reactions.Take(500)) rSheet.Add([.. fields.Select(f => Text(r![f]))]);
            sheets["Reactions"] = rSheet;
        }
        if (Data("get_critical_results") is { } critical)
        {
            var eSheet = new List<string[]>
            {
                new[] { "Signed extremes", Text(critical["function"]), Text(critical["axis"]), Text(critical["units"]) },
                new[] { "Field", "Extreme", "Value", "Object", "Case", "Station", "Step" }
            };
            foreach (var c in critical["controls"]!.AsArray())
            {
                var source = c!["Rows"]?[0];
                eSheet.Add([Text(c["Field"]), Text(c["Extreme"]), Text(c["Value"]), Text(source?["Obj"]), Text(source?["LoadCase"]), Text(source?["ObjSta"]), Text(source?["StepNum"])]);
            }
            sheets["Extremes"] = eSheet;
        }
        return sheets;
    }
}
