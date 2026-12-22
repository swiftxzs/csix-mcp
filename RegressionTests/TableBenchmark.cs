using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using Row = System.Collections.Generic.Dictionary<string, object?>;

// Licensed runs on a disposable model in a hidden application started here.
internal static class TableBenchmark
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    internal static async Task Run(ProductConfig product, int members, int runs, string? output)
    {
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var temp = Directory.CreateTempSubdirectory("csix-table-");
        var server = new McpServer("tables", "1");
        CsiBridgeTools.RegisterAll(server, com, new CsiDocs(com.InstallDir, product));
        RvtStyleTools.RegisterAll(server, com, new CsiDocs(com.InstallDir, product), new TargetSafety(temp.FullName), new ToolBaker());
        async Task<JsonNode> Call(string name, object? input = null) => JsonSerializer.SerializeToNode(
            await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject()))!;
        async Task<string> Fails(string name, object input)
        {
            try { await Call(name, input); }
            catch (Exception e) { return e.Message; }
            throw new Exception("Expected a failure from " + name);
        }
        string NewCsv() => Path.Combine(temp.FullName, Guid.NewGuid().ToString("N") + ".csv");
        var clock = Stopwatch.StartNew();
        var report = new JsonObject { ["product"] = product.Key, ["members"] = members, ["runs"] = runs };
        try
        {
            string model = Path.Combine(temp.FullName, "test" + product.FileExt), dead = "", member = "";
            string material = "Größe 鋼, \"A\"";
            await com.Sta.RunAsync(() =>
            {
                com.Connect("start", null, Path.Combine(com.InstallDir, product.ProcessName + ".exe"), false);
                Console.WriteLine($"Started after {clock.Elapsed.TotalSeconds:F0}s");
                com.Checked("InitializeNewModel", new object?[] { 6 });
                com.Checked("File.NewBlank");
                for (int i = 0; i < members; i++)
                {
                    double x = i % 50 * 4 + 1 / 3d, y = i / 50 * 4 + 1 / 7d;
                    member = (string)com.Checked("FrameObj.AddByCoord", new object?[] { x, y, 0d, x, y, 3d, null }).Outputs["Name"]!;
                    string foot = (string)com.Checked("FrameObj.GetPoints", new object?[] { member }).Outputs["Point1"]!;
                    com.Checked("PointObj.SetRestraint", new object?[] { foot, new[] { true, true, true, true, true, true } });
                }
                com.Checked("PropMaterial.SetMaterial", new object?[] { material, 1 });
                dead = Engineering.Names(com, "LoadCases.GetNameList").First(n => n.Equals("DEAD", StringComparison.OrdinalIgnoreCase));
                com.Checked("File.Save", new Row { ["FileName"] = model });
                return true;
            });
            Console.WriteLine($"Model saved after {clock.Elapsed.TotalSeconds:F0}s");
            await Call("run_analysis", new { cases = new[] { dead }, confirm_execution = true });
            report["build"] = com.ProductBuild;
            Console.WriteLine($"{product.Key} {com.ProductBuild} ready with {members} frames after {clock.Elapsed.TotalSeconds:F0}s");

            // Native streaming must equal the array export byte for byte.
            var keys = (await Call("list_tables"))["tables"]!.AsArray().Select(t => (string)t!["TableKey"]!).ToArray();
            var exact = new JsonObject();
            string bulk = "", coordinates = "";
            foreach (string key in keys.Where(k => k.StartsWith("Material Prop") || k is "Joint Coordinates" or "Point Object Connectivity"
                or "Program Control" or "Joint Displacements" or "Element Forces - Frames" or "Element Forces - Columns"))
            {
                string path = NewCsv(), control = NewCsv();
                var cases = new[] { dead };
                JsonNode native;
                try { native = await Call("get_table", new { table_key = key, load_cases = cases, csv_path = path, max_rows = 3 }); }
                catch (CsiError e) { exact[key] = e.Message; continue; }
                int count = await com.Sta.RunAsync(() =>
                {
                    using var filter = TableSelection.Use(com, "Cases", [dead]);
                    return ArrayExport(com, key, control);
                });
                foreach (var (a, b, i) in File.ReadLines(path).Zip(File.ReadLines(control)).Select((x, i) => (x.First, x.Second, i)).Where(x => x.First != x.Second).Take(3))
                    Console.WriteLine($"{key} line {i + 1}\n  native {a}\n  array  {b}");
                Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(control)), "Different export for " + key);
                Check((int)native["total_rows"]! == count && native["rows"]!.AsArray().Count == Math.Min(3, count), "Row count for " + key);
                exact[key] = $"{count} rows, {native["export_method"]}, identical";
                if (key.StartsWith("Material Prop") && File.ReadAllText(path).Contains("Größe 鋼, \"\"A\"\"")) report["unicode_and_quotes"] = true;
                if (key.StartsWith("Element Forces")) bulk = key;
                if (key is "Joint Coordinates" or "Point Object Connectivity") coordinates = key;
            }
            report["exports"] = exact;
            Console.WriteLine(exact);
            Check((bool?)report["unicode_and_quotes"] == true, "Material name was not exported exactly");
            Check(bulk != "" && coordinates != "", "Missing benchmark tables");
            string frameColumn = bulk.EndsWith("Columns") ? "UniqueName" : "Frame";
            string filtered = NewCsv();
            var some = await Call("get_table", new { table_key = bulk, load_cases = new[] { dead }, csv_path = filtered, filter = new JsonObject { [frameColumn] = member } });
            Check((int)some["total_rows"]! is > 0 and < 50 && (string?)some["export_method"] == "native-stream", "Filtered stream");
            await Fails("get_table", new { table_key = bulk, load_cases = new[] { dead }, csv_path = filtered });
            Check(File.ReadLines(filtered).Count() == (int)some["total_rows"]! + 1, "Existing file was replaced");
            await Fails("get_table", new { table_key = bulk, csv_path = NewCsv(), filter = new JsonObject { ["Nope"] = "1" } });

            // Same rows, first through CSI's file, then through the array API and per-object calls.
            await com.Sta.RunAsync(() => com.Checked("DatabaseTables.SetLoadCasesSelectedForDisplay", new object?[] { new[] { dead } }));
            report["stream_export"] = await Call("benchmark_tools", new { tool = "get_table", runs, args = new { table_key = bulk, csv_path = "x.csv", max_rows = 1 } });
            report["array_export"] = await com.Sta.RunAsync(() => Measure(runs, () => { string f = NewCsv(); ArrayExport(com, bulk, f); File.Delete(f); }));
            report["bulk_coordinates"] = await com.Sta.RunAsync(() => Measure(runs, () => TableRows(com, coordinates)));
            report["object_coordinates"] = await com.Sta.RunAsync(() => Measure(Math.Min(runs, 5), () =>
            {
                foreach (var name in Engineering.Names(com, "PointObj.GetNameList"))
                    com.Checked("PointObj.GetCoordCartesian", new object?[] { name });
            }));

            // Cold, warm and uncached reads must agree.
            object Query(bool use_cache) => new { function = "FrameForce", name = member, item_type = "Object", cases = new[] { dead }, use_cache, max_rows = 1000 };
            string Status(JsonNode n) => (string)n["cache"]!["status"]!;
            var off = await Call("get_results", Query(false));
            var cold = await Call("get_results", Query(true));
            var warm = await Call("get_results", Query(true));
            Check(Status(off) == "bypassed" && Status(cold) == "miss" && Status(warm) == "hit", $"Cache states {Status(off)}, {Status(cold)}, {Status(warm)}: {cold["cache"]}");
            Check(JsonNode.DeepEquals(off["rows"], warm["rows"]) && JsonNode.DeepEquals(cold["rows"], warm["rows"]), "Cached rows differ");
            object All(bool use_cache) => new { function = "FrameForce", cases = new[] { dead }, use_cache, max_rows = 5, cursor = 0 };
            report["results_uncached"] = await Call("benchmark_tools", new { tool = "get_results", runs, args = All(false) });
            report["results_cached"] = await Call("benchmark_tools", new { tool = "get_results", runs, args = All(true) });

            // Changes made behind the gateway's back.
            await com.Sta.RunAsync(() => com.Checked("SetPresentUnits", new object?[] { 5 }));
            var units = await Call("get_results", Query(true));
            Check(Status(units) == "miss" && !JsonNode.DeepEquals(units["rows"], warm["rows"]), "Stale units");
            await com.Sta.RunAsync(() =>
            {
                com.Checked("SetPresentUnits", new object?[] { 6 });
                com.Checked("SetModelIsLocked", new object?[] { false });
                return true;
            });
            Check(!(await TryStatus(Query(true))).StartsWith("hit"), "Reused results of an unlocked model");
            await com.Sta.RunAsync(() =>
            {
                com.Checked("LoadPatterns.SetSelfWTMultiplier", new object?[] { dead, 2d });
                com.Checked("Analyze.RunAnalysis");
                return true;
            });
            var changed = await Call("get_results", Query(true));
            Check(Status(changed) != "hit" && !JsonNode.DeepEquals(changed["rows"], warm["rows"]), "Reused results after an outside analysis");
            Check(Math.Abs((double)changed["rows"]![0]!["P"]! / (double)warm["rows"]![0]!["P"]! - 2) < 1e-6, "Changed load was not read");
            await Call("run_analysis", new { cases = new[] { dead }, confirm_execution = true });
            Check(Status(await Call("get_results", Query(true))) == "miss", "Reanalysis must start a new entry");
            Check(Status(await Call("get_results", new { function = "FrameForce", name = member, item_type = "Object" })) == "bypassed", "Implicit selection");

            // Compact context against the full inventory.
            var profile = await Call("get_model_profile");
            var full = await Call("get_model_context", new { detail = "full" });
            int small = profile.ToJsonString().Length, large = full.ToJsonString().Length;
            Check((int)profile["frames"]! == members && small < large, $"Compact profile {small} vs {large}");
            report["context_chars"] = new JsonObject { ["profile"] = small, ["full_context"] = large };
            report["passed"] = true;

            async Task<string> TryStatus(object query)
            {
                try { return Status(await Call("get_results", query)); }
                catch (CsiError e) { return "error " + e.Message; }
            }
        }
        finally
        {
            if (com.IsConnected) await com.Sta.RunAsync(() => com.Disconnect(true));
        }
        Console.WriteLine(report.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (output != null) File.WriteAllText(output, report.ToJsonString(new() { WriteIndented = true }) + "\n");
        temp.Delete(true);
    }

    static (List<string> Fields, List<object?> Data) TableRows(CsiBridgeCom com, string key)
    {
        var raw = com.Checked("DatabaseTables.GetTableForDisplayArray", new Row
            { ["TableKey"] = key, ["FieldKeyList"] = new[] { "" }, ["GroupName"] = "All" }).Outputs;
        return (((List<object?>)CsiBridgeCom.Pick(raw, "included")!).Select(x => (string)x!).ToList(),
            CsiBridgeCom.Pick(raw, "tabledata") as List<object?> ?? []);
    }

    static int ArrayExport(CsiBridgeCom com, string key, string path)
    {
        var (fields, data) = TableRows(com, key);
        return TableExport.Write(path, fields, CsiBridgeCom.ViewFromFlat(fields, data, data.Count / fields.Count)
            .Select(r => fields.Select(f => TableExport.Text(r[f]))));
    }

    static JsonObject Measure(int runs, Action action)
    {
        var times = new List<double>();
        GC.Collect();
        long allocated = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < runs; i++)
        {
            var clock = Stopwatch.StartNew();
            action();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        return new() { ["runs"] = runs, ["p50_ms"] = Benchmark.Percentile(times, .5), ["p95_ms"] = Benchmark.Percentile(times, .95),
            ["max_ms"] = times.Max(), ["allocated_bytes"] = GC.GetTotalAllocatedBytes(true) - allocated };
    }

    internal static void Offline(string folder)
    {
        string raw = Path.Combine(folder, "native.txt"), csv = Path.Combine(folder, "native.csv");
        const char s = TableExport.Separator;
        void Raw(string text, System.Text.Encoding? encoding = null) => File.WriteAllText(raw, text.Replace('|', s), encoding ?? new System.Text.UTF8Encoding(false));
        Raw("Name|Value\r\nKN, m|0,333\r\n=1+1|\"q\"\r\nB|\r\n");
        var all = TableExport.FromNative(raw, null, 2, csv)!;
        Check((int)all["count"]! == 3 && ((List<Row>)all["rows"]!).Count == 2 && all["truncated"] is true &&
            File.ReadAllText(csv) == "Name,Value\r\n\"KN, m\",\"0,333\"\r\n'=1+1,\"\"\"q\"\"\"\r\nB,\r\n", "Native CSV conversion");
        File.Delete(csv);
        Check((int)TableExport.FromNative(raw, new() { ["value"] = "0,333" }, 5, csv)!["count"]! == 1, "Streamed filter");
        File.Delete(csv);
        // A line break in a cell, an extra separator and unreadable text all fall back without leaving output.
        foreach (var (text, encoding) in new (string, System.Text.Encoding?)[] { ("A|B\r\n1|x\r\ny\r\n", null), ("A|B\r\n1|2|3\r\n", null),
            ("A\r\n1\r\n", null), ("A|A\r\n1|2\r\n", null), ("A|B\r\nGröße|1\r\n", System.Text.Encoding.Latin1), ("", null) })
        {
            Raw(text, encoding);
            Check(TableExport.FromNative(raw, null, 5, csv) == null && !File.Exists(csv), "Ambiguous native file: " + text);
        }
        (string, string)[] known = [("UniqueName", "Unique Name"), ("P", "P"), ("A", "Same"), ("B", "Same")];
        Check(TableExport.Keys(["Unique Name", "P"], known)!.SequenceEqual(["UniqueName", "P"]) &&
            TableExport.Keys(["P", "Same"], known) == null && TableExport.Keys(["P", "Other"], known) == null, "Display headings");
        Check(Directory.GetFiles(folder, ".csix-*.tmp").Length == 0, "Leftover partial export");

        List<string> one = ["DEAD"];
        string? Reason(bool hidden = true, bool locked = true, bool analyzed = true, string? units = "kN_m_C", List<string>? cases = null,
            List<string>? combos = null, string scope = "Object", string name = "1") => ResultCache.Bypass(hidden, locked, analyzed, "m.sdb", units, cases ?? one, combos, scope, name);
        Check(Reason() == null && Reason(scope: "Group", name: "ALL") == null, "Cache eligibility");
        Check(new[] { Reason(hidden: false), Reason(locked: false), Reason(analyzed: false), Reason(units: null), Reason(cases: []),
            Reason(combos: ["C"]), Reason(scope: "Group", name: "G1"), Reason(scope: "Selection") }.All(r => r != null), "Cache bypass");
        var cache = new ResultCache(40);
        Row Data(int n) => new() { ["x"] = Enumerable.Repeat<object?>(1, n).ToList() };
        for (int i = 0; i < 6; i++) cache.Add(i.ToString(), Data(10));
        cache.Add("big", Data(11));
        Check(cache.Count == 4 && !cache.TryGet("0", out _) && cache.TryGet("5", out _) && !cache.TryGet("big", out _), "Bounded cache");
        cache.Clear();
        Check(cache.Count == 0, "Cleared cache");
        string model = Path.Combine(folder, "stamp.sdb");
        Check(ResultCache.Stamp(model) == null, "No analysis files");
        File.WriteAllText(Path.ChangeExtension(model, ".Y_"), "a");
        string first = ResultCache.Stamp(model)!;
        File.WriteAllText(Path.Combine(folder, "other.Y_"), "a");
        Check(first == ResultCache.Stamp(model), "Unrelated analysis file");
        File.WriteAllText(Path.ChangeExtension(model, ".Y_"), "ab");
        Check(first != ResultCache.Stamp(model), "Changed analysis file");
        double[] samples = Enumerable.Range(1, 100).Select(i => (double)i).ToArray();
        Check(Benchmark.Percentile(samples, .5) == 50 && Benchmark.Percentile(samples, .95) == 95 && Benchmark.Percentile(samples, .99) == 99 &&
            Benchmark.Percentile(samples[..19], .95) == null && Benchmark.Percentile(samples[..20], .95) == 19 && Benchmark.Percentile([], .5) == null, "Percentiles");
        Console.WriteLine("Table export and cache checks passed.");
    }
}
