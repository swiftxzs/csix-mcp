using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using Cut = CSiBridge.Mcp.BridgeBatches.Cut;
using Row = System.Collections.Generic.Dictionary<string, object?>;

internal static class BridgeScopeChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    internal static void Offline()
    {
        HashSet<Cut> cuts = [new("0", "After"), new("6,5", "Before"), new("6,5", "After"), new("12", "Before")];
        Row Range(string side = "Both", string from = "Bridge Start", string? start = null, string to = "Bridge End", string? end = null) =>
            new() { ["DesReqName"] = "R", ["Location"] = side, ["StartType"] = from, ["StartSta"] = start, ["EndType"] = to, ["EndSta"] = end };
        int Count(params Row[] rows) => BridgeBatches.Scope(rows, ["R"], cuts)["R"].Count;
        Check(Count(Range()) == 4 && Count(Range("Before")) == 2 && Count(Range(to: "User Defined", end: "6,5")) == 3 &&
            Count(Range(from: "User Defined", start: "7")) == 1, "Station range selection");
        Check(Count(Range("After", to: "User Defined", end: "1"), Range("Before", "User Defined", "11", "User Defined", "13")) == 2, "Several ranges");
        foreach (var bad in new[] { Range("Middle"), Range(from: "Pier"), Range(from: "User Defined"), Range(from: "User Defined", start: "9", to: "User Defined", end: "8"),
            Range(from: "User Defined", start: "7", to: "User Defined", end: "8"), Range(to: "User Defined", end: "6,4999") })
        {
            try { Count(bad); }
            catch (CsiError) { continue; }
            throw new Exception("Accepted range " + JsonSerializer.Serialize(bad));
        }
        try { BridgeBatches.Scope([Range()], ["R", "Other"], cuts); throw new Exception("Accepted a request without a range"); }
        catch (CsiError) { }
        var evidence = JsonSerializer.SerializeToNode(new { cuts, types = new { A = "x", B = "y" }, request_cuts = new { A = new[] { new Cut("0", "After") } } })!;
        var scope = BridgeBatches.ReadScope(evidence);
        Check(scope["A"].Count == 1 && scope["B"].Count == 4, "Stored station scope");
        Row Status(string station, string side, string status) => new() { ["DesReqName"] = "A", ["Station"] = station, ["Location"] = side, ["Status"] = status };
        var single = new Dictionary<string, HashSet<Cut>> { ["A"] = scope["A"] };
        Row[] listed = [Status("0", "After", "0"), Status("6,5", "Before", "53"), Status("6,5", "After", "53"), Status("12", "Before", "53")];
        BridgeBatches.ValidateCoverage(listed, single, cuts);
        BridgeBatches.ValidateCoverage([listed[0]], single, null);
        foreach (var (rows, all) in new (Row[], HashSet<Cut>?)[]
        {
            (listed[..3], cuts), ([.. listed[..3], listed[0]], cuts), ([.. listed[..3], Status("12", "Before", "0")], cuts),
            ([Status("0", "After", "53"), .. listed[1..]], cuts), ([.. listed[..3], Status("12", "Before", "2")], cuts), (listed[..2], null), ([], null)
        })
        {
            try { BridgeBatches.ValidateCoverage(rows, single, all); }
            catch (CsiError) { continue; }
            throw new Exception("Accepted incomplete or unexpected coverage");
        }
        Check(BridgeBatches.CodeWarning("AASHTO LRFD 2017") is null && BridgeBatches.CodeWarning("AASHTO LRFD 2014")!.Contains("2014"), "Design code warning");
        try { BridgeBatches.CodeWarning("AASHTO LRFD 2024"); throw new Exception("Accepted LRFD 2024"); }
        catch (CsiError) { }
        Dictionary<string, string> before = new() { ["Flexure"] = "A", ["Shear"] = "B" };
        Check(BridgeDemands.Moved(before, new() { ["Flexure"] = "A", ["Shear"] = "B", ["New"] = "C" }) is null &&
            BridgeDemands.Moved(before, new() { ["Flexure"] = "C" }) is { } text && text.Contains("Flexure (was A), Shear (was B)") &&
            BridgeDemands.Moved(null, before) is not null, "Reassigned request warning");
        Console.WriteLine("Bridge station range checks passed.");
    }

    // Shows which station sides CSI designed in a retained batch. Works on a copy.
    internal static async Task Inspect(string source)
    {
        using var com = new CsiBridgeCom(ProductConfig.CSiBridge);
        string copy = Path.Combine(Directory.CreateTempSubdirectory("csix-inspect-").FullName, "design.bdb");
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(source)!, "design.*")) File.Copy(file, Path.ChangeExtension(copy, Path.GetExtension(file)));
        await com.Sta.RunAsync(() =>
        {
            com.Connect("start", visible: false);
            try
            {
                com.Checked("File.OpenFile", new object[] { copy });
                foreach (var t in CsiBridgeCom.RowsFromColumns(com.Checked("DatabaseTables.GetAvailableTables").Outputs, CsiBridgeCom.CountKey(com.Checked("DatabaseTables.GetAvailableTables").Outputs)))
                    if (((string?)t["TableKey"])!.StartsWith("Bridge Super Design")) Console.WriteLine("TABLE " + t["TableKey"]);
                foreach (var r in BridgeDemands.Table(com, "Bridge DesReqSuper 02 - Station Ranges")) Console.WriteLine(JsonSerializer.Serialize(r));
                foreach (var g in BridgeDemands.Table(com, "Bridge Super Design - Design Result Status").GroupBy(r => r["DesReqName"]))
                    Console.WriteLine(g.Key + ": " + string.Join(" ", g.Select(r => $"{r["Station"]}{r["Location"]}={r["Status"]}")));
            }
            finally { com.Disconnect(true); }
            return true;
        });
    }

    // range: partial stations on one bridge. multi: two bridges in one model. code:NAME: another design code.
    internal static async Task Run(string kind, string output)
    {
        var product = ProductConfig.CSiBridge;
        using var com = new CsiBridgeCom(product);
        var temp = Directory.CreateTempSubdirectory("csix-scope-");
        string model = Path.Combine(temp.FullName, "scope.bdb"), name = "", job;
        var server = new McpServer("scope", "1");
        CsiBridgeTools.RegisterAll(server, com, new CsiDocs(com.InstallDir, product));
        RvtStyleTools.RegisterAll(server, com, new CsiDocs(com.InstallDir, product), new TargetSafety(temp.FullName), new ToolBaker());
        async Task<JsonNode> Call(string tool, object input) => JsonSerializer.SerializeToNode(
            await server.InvokeToolInternalAsync(tool, JsonSerializer.SerializeToNode(input)!.AsObject()))!;
        var clock = Stopwatch.StartNew();
        void Log(string text) => Console.WriteLine($"{clock.Elapsed.TotalSeconds:F0}s {text}");
        string? code = null;
        try
        {
            await com.Sta.RunAsync(() => com.Connect("start", visible: false));
            await Call("new_bridge_model", new { span_lengths = new[] { 24d }, section_type = 7, confirm_model = "UNSAVED", confirm_destructive = true });
            name = await com.Sta.RunAsync(() => Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetNameList").Single());
            await Call("update_bridge_object", new { name, same_parameters = false, max_deck_segment_length = 12d });
            if (kind == "multi")
            {
                await com.Sta.RunAsync(() =>
                {
                    com.Checked("BridgeModeler_1.LayoutLine.AddCopy", new object?[] { "LINE2", Engineering.Names(com, "BridgeModeler_1.LayoutLine.GetNameList")[0] });
                    com.Checked("BridgeModeler_1.LayoutLine.SetGeneralData", new object?[] { "LINE2", "GLOBAL", 0d, 40d, 0d });
                    com.Checked("BridgeModeler_1.BridgeObject.AddCopy", new object?[] { "OTHER", name });
                    return com.Checked("BridgeModeler_1.BridgeObject.SetLayoutLine", new object?[] { "OTHER", "LINE2" });
                });
                await Call("update_bridge_object", new { name = "OTHER", same_parameters = false, max_deck_segment_length = 12d });
                Log("Second bridge added");
            }
            if (kind.StartsWith("code:")) await Call("bridge_design_codes", new { superstructure_code = kind[5..] });
            Task Requests(string step) => com.Sta.RunAsync(() =>
            {
                Log(step + ": " + string.Join(", ", BridgeDemands.Table(com, "Bridge DesReqSuper 01 - General").Select(r => r.ContainsKey("BridgeObj") ? $"{r["BridgeObj"]}/{r["DesReqName"]}" : JsonSerializer.Serialize(r))));
                return true;
            });
            string Warnings(JsonNode result) => (result["Outputs"] ?? result["outputs"])!["warnings"]?.ToJsonString() ?? "";
            if (kind == "multi")
            {
                string first = Warnings(await Call("generate_default_bridge_loads", new { name = "OTHER" }));
                Check(first == "", "Unexpected warning without earlier requests " + first);
            }
            string warned = Warnings(await Call("generate_default_bridge_loads", new { name }));
            await Requests("Generated for " + name + " " + warned);
            Check(warned.Contains("(was OTHER)") == (kind == "multi"), "Reassigned request warning");
            if (kind == "multi")
            {
                // The default generator moves existing requests to the named bridge, so the second set is added directly.
                await com.Sta.RunAsync(() =>
                {
                    foreach (var request in Engineering.Names(com, "BridgeDesign.Request.GetNameList"))
                    {
                        string other = "Other " + request;
                        com.Checked("BridgeDesign.Request.Add", new object?[] { other, com.Checked("BridgeDesign.Request.GetRequestType", new object?[] { request }).Outputs.Values.First(v => v is int) });
                        com.Checked("BridgeDesign.Request.SetBridgeObject", new object?[] { other, "OTHER" });
                        var demand = BridgeDemands.Table(com, "Bridge DesReqSuper 03 - Demand Sets").First(d => (string?)d["DesReqName"] == request);
                        com.Checked("BridgeDesign.Request.Superstructure.AddDemand", new object?[] { other, "DSet-1" });
                        com.Checked("BridgeDesign.Request.Superstructure.SetDemandCombo", new object?[] { other, "DSet-1", demand["Combo"] });
                    }
                    foreach (var r in BridgeDemands.Table(com, "Bridge DesReqSuper 01 - General")) Log(JsonSerializer.Serialize(r));
                    return true;
                });
                await Requests("Added for OTHER");
                Check(await com.Sta.RunAsync(() => BridgeDemands.Table(com, "Bridge DesReqSuper 01 - General").GroupBy(r => r["BridgeObj"]).Count()) == 2, "Expected requests on both bridges");
            }
            foreach (var pending in await com.Sta.RunAsync(() => Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges")))
            {
                Log("Updating " + pending);
                await Call("update_bridge_object", new { name = pending, same_parameters = false, max_deck_segment_length = 12d });
            }
            code = (string?)(await Call("bridge_design_codes", new { }))["superstructure_code"];
            await com.Sta.RunAsync(() =>
            {
                var demands = BridgeDemands.Table(com, "Bridge DesReqSuper 03 - Demand Sets");
                foreach (var r in BridgeDemands.Table(com, "Bridge DesReqSuper 01 - General"))
                {
                    string request = (string)r["DesReqName"]!, type = (string)r["CheckType"]!;
                    Log($"{r["BridgeObj"]} {request} {type}, {demands.Count(d => (string?)d["DesReqName"] == request)} demand sets");
                    foreach (var extra in demands.Where(d => (string?)d["DesReqName"] == request).Skip(2))
                        com.Checked("BridgeDesign.Request.Superstructure.DeleteDemand", new object?[] { request, extra["DmndSet"] });
                    // One, two and one-sided ranges that end exactly on, between and beyond section cuts.
                    object?[] range = type.EndsWith("Flexure") ? [request, 1, new[] { 1 }, new[] { true }, new[] { true }, new[] { 5d }, new[] { 12d }]
                        : type.EndsWith("Shear") ? [request, 1, new[] { 2 }, new[] { true }, new[] { false }, new[] { 12d }, new[] { 0d }]
                        : [request, 2, new[] { 3, 1 }, new[] { false, true }, new[] { true, true }, new[] { 0d, 17d }, new[] { 6d, 30d }];
                    com.Checked("BridgeDesign.Request.Superstructure.SetStationRanges", range);
                }
                foreach (var r in BridgeDemands.Table(com, "Bridge DesReqSuper 02 - Station Ranges")) Log(JsonSerializer.Serialize(r));
                com.Checked("File.Save", new Row { ["FileName"] = model });
                return true;
            });
            await Call("run_analysis", new { confirm_execution = true });
            await Call("save_model", new { path = model });
            Log("Analyzed and saved with " + code);
            var ready = await Call("validate_bridge_design", new { name });
            Check((bool?)ready["can_proceed"] == true, "Not ready " + ready["issues"]);
            var bytes = File.ReadAllBytes(model);
            if (code == "AASHTO LRFD 2024")
            {
                try { await BridgeBatches.Run(com, name, 300, 1); }
                catch (CsiError e) when (e.Message.Contains("does not support AASHTO LRFD 2024"))
                {
                    Log("Rejected before launch: " + e.Message);
                    return;
                }
                throw new Exception("Accepted LRFD 2024");
            }
            var report = JsonSerializer.SerializeToNode(await BridgeBatches.Run(com, name, 300, 1))!;
            job = (string)report["job_id"]!;
            Check((bool?)report["coverage_verified"] == true && report["batches"]!.AsArray().Count == 2 && bytes.SequenceEqual(File.ReadAllBytes(model)), "Batch coverage");
            Log($"Batches verified, station sides {report["request_station_sides"]!.ToJsonString()}, job {job}");
        }
        finally { if (com.IsConnected) await com.Sta.RunAsync(() => com.Disconnect(true)); }
        string reference = await BridgeReference.Run(job, 400);
        BridgeComparison.Run(job, reference, output);
        var matrix = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "matrix.json")))!;
        Log($"{kind} {code}: {matrix["counts"]!.ToJsonString()}, reference {matrix["reference_seconds"]}s");
        var counts = matrix["counts"]!.AsObject();
        Check(!counts.ContainsKey("unverified") && !counts.ContainsKey("provisional_value_difference"), "Partitioned values differ from the uninterrupted run");
    }
}
