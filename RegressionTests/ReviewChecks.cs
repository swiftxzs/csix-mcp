using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using Chord = CSiBridge.Mcp.StructuralTools.Chord;
using Row = System.Collections.Generic.Dictionary<string, object?>;

internal static class ReviewChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }
    static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

    internal static void Offline(string folder)
    {
        Chord C(string name, params double[] p) => new(name, p[..3], p[3..]);
        var none = Overlaps.Find([C("a", 0, 0, 0, 4, 0, 0), C("b", 4, 0, 0, 8, 0, 0), C("c", 2, -1, 0, 2, 1, 0), C("d", 0, 1e-3, 0, 4, 1e-3, 0)]);
        Check(none.Count == 0 && none.ExcessLength == 0 && Near(none.NetLength, 14), "Touching, crossing and parallel members");
        // Hand count: covered 0..7 is 7, gross is 4 + 4 + 2 = 10.
        var some = Overlaps.Find([C("a", 0, 0, 0, 4, 0, 0), C("b", 7, 0, 0, 3, 0, 0), C("c", 1, 0, 0, 3, 0, 0)]);
        Check(some.Count == 2 && Near(some.ExcessLength, 3) && Near(some.NetLength, 7), $"Partial overlap {some}");
        var stacked = Overlaps.Find([C("a", 1, 1, 0, 1, 1, 3), C("b", 1, 1, 3, 1, 1, 0), C("c", 1, 1, 0, 1, 1, 3)]);
        Check(stacked.Count == 3 && Near(stacked.ExcessLength, 6) && Near(stacked.NetLength, 3), "Repeated vertical members");
        var skew = Overlaps.Find([C("a", 0, 0, 0, 3, 3, 3), C("b", 2, 2, 2, 5, 5, 5)]);
        Check(skew.Count == 1 && Near(skew.Pairs[0].Length, Math.Sqrt(3)), "Inclined overlap");
        Check(Overlaps.Find([]).NetLength == 0, "No frames");
        Check(Overlaps.Find([C("a", 0, 0, 0, 4, 0, 0), C("b", 1, 0, 0, 2, 0, 0), C("c", 2, 0, 0, 3, 0, 0)], 1) is { Count: 2, Pairs.Count: 1 }, "Limited pair list");

        Chord[] cross = [C("A", 0, 0, 0, 3, 0, 3), C("B", 0, 0, 3, 3, 0, 0)];
        string svg = StructuralTools.Draw(cross, "XZ", "m", ["A"]);
        Check(svg.Split("#d9480f").Length == 2 && svg.IndexOf("<title>B") < svg.IndexOf("<title>A"), "Highlighted member on top");
        Check(!StructuralTools.Draw(cross, "XZ", "m").Contains("#d9480f"), "No highlight by default");
        var area = new StructuralTools.AreaPoly("S1", [[0, 0, 0], [3, 0, 0], [3, 0, 3], [0, 0, 3]]);
        string richSvg = StructuralTools.Draw(cross, "XZ", "m", ["A"], [area], [[0, 0, 0], [3, 0, 0]]);
        Check(richSvg.Contains("<polygon") && richSvg.Contains("#2b8a3e") && richSvg.Contains("1 areas") && richSvg.Contains("2 supports"), "Areas and supports in SVG");
        byte[] png = StructuralTools.RenderPng(cross, "XZ", "m", ["A"], [area], [[0, 0, 0]]);
        Check(png.Length > 500 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47, "Valid PNG raster render");

        // Story screening checks (ASCE7-22 & EC8)
        Row[] storyList = [
            new() { ["StoryNames"] = "S1", ["StoryElevs"] = 3.0 },
            new() { ["StoryNames"] = "S2", ["StoryElevs"] = 6.0 },
            new() { ["StoryNames"] = "S3", ["StoryElevs"] = 9.0 }
        ];
        StoryAudit.Evidence[] storyEvidence = [
            new("Story Max Over Avg Drifts", 1, new() { ["Story"] = "S1", ["Ratio"] = "1.45" }),
            new("Story Max Over Avg Drifts", 2, new() { ["Story"] = "S2", ["Ratio"] = "1.25" }),
            new("Story Max Over Avg Drifts", 3, new() { ["Story"] = "S3", ["Ratio"] = "1.05" }),
            new("Story Stiffness", 4, new() { ["Story"] = "S1", ["StiffX"] = "550" }),
            new("Story Stiffness", 5, new() { ["Story"] = "S2", ["StiffX"] = "1000" }),
            new("Story Stiffness", 6, new() { ["Story"] = "S3", ["StiffX"] = "1000" }),
            new("Story Drifts", 7, new() { ["Story"] = "S1", ["Drift"] = "0.025" }),
            new("Story Drifts", 8, new() { ["Story"] = "S2", ["Drift"] = "0.015" }),
            new("Story Drifts", 9, new() { ["Story"] = "S3", ["Drift"] = "0.010" })
        ];
        var asce = JsonSerializer.SerializeToNode(StoryAudit.Screen("ASCE7-22", "X", storyList, storyEvidence, 0.020))!;
        var findings = asce["findings"]!.AsArray();
        Check(findings.Any(f => (string?)f!["story"] == "S1" && (string?)f["check"] == "torsional_irregularity" && (string?)f["severity"] == "extreme"), "ASCE extreme torsion");
        Check(findings.Any(f => (string?)f!["story"] == "S2" && (string?)f["check"] == "torsional_irregularity" && (string?)f["severity"] == "irregular"), "ASCE torsion");
        Check(findings.Any(f => (string?)f!["story"] == "S1" && (string?)f["check"] == "soft_story_stiffness" && (string?)f["severity"] == "extreme"), "ASCE extreme soft story");
        Check(findings.Any(f => (string?)f!["story"] == "S1" && (string?)f["check"] == "allowable_drift"), "Allowable drift exceeded");
        Check(!findings.Any(f => (string?)f!["story"] == "S3"), "Clean story S3 should have no findings");
        var ec8 = JsonSerializer.SerializeToNode(StoryAudit.Screen("EC8", "X", storyList, storyEvidence, null))!;
        Check(ec8["findings"]!.AsArray().Count >= 3, "EC8 screening findings");

        // Dynamic CSI settings discovery
        var fakeLocal = Path.Combine(folder, "fake-local");
        var et22 = Path.Combine(fakeLocal, "Computers and Structures", "ETABS 22", "ETABSv22.settings");
        var et23 = Path.Combine(fakeLocal, "Computers and Structures", "ETABS 23", "ETABSv23.settings");
        Directory.CreateDirectory(Path.GetDirectoryName(et22)!);
        Directory.CreateDirectory(Path.GetDirectoryName(et23)!);
        File.WriteAllText(et22, "<Settings/>");
        File.WriteAllText(et23, "<Settings/>");
        Check(ConfigurationDoctor.FindSettingsFile(ProductConfig.ETABS, fakeLocal) == et23, "Dynamic settings picks newest major version");

        // Direct review.json comparison
        string r1 = Path.Combine(folder, "rev1.json"), r2 = Path.Combine(folder, "rev2.json");
        File.WriteAllText(r1, """{"schema_version":1,"product":"etabs","identity":{"model_file":"a.edb","present_units":"kN_m_C"},"steps":[{"Tool":"get_model_profile","Subject":"","Outcome":"ok","Data":{"points":10,"frames":12,"areas":2,"load_cases":3}},{"Tool":"material_takeoff","Subject":"","Outcome":"ok","Data":{"totalLength":36.0,"net_frame_length":36.0,"knownWeight":100.0,"overlap_count":0,"incomplete":0}},{"Tool":"verify_analysis","Subject":"","Outcome":"ok","Data":{"base_reactions":[{"LoadCase":"DEAD","StepType":"","StepNum":1,"FX":0,"FY":0,"FZ":100.0,"MX":0,"MY":0,"MZ":0}]}}]}""");
        File.WriteAllText(r2, """{"schema_version":1,"product":"etabs","identity":{"model_file":"b.edb","present_units":"kN_m_C"},"steps":[{"Tool":"get_model_profile","Subject":"","Outcome":"ok","Data":{"points":10,"frames":14,"areas":2,"load_cases":3}},{"Tool":"material_takeoff","Subject":"","Outcome":"attention","Data":{"totalLength":42.0,"net_frame_length":42.0,"knownWeight":120.0,"overlap_count":0,"incomplete":0}},{"Tool":"verify_analysis","Subject":"","Outcome":"ok","Data":{"base_reactions":[{"LoadCase":"DEAD","StepType":"","StepNum":1,"FX":0,"FY":0,"FZ":120.0,"MX":0,"MY":0,"MZ":0}]}}]}""");
        var cmp = JsonSerializer.SerializeToNode(RevisionTools.CompareReviews(r1, r2, 1e-6, 0))!;
        Check(cmp["step_outcome_changes"]!.AsArray().Count == 1, "Review outcome change detected");
        Check(cmp["numeric_changes"]!.AsArray().Any(n => (string?)n!["metric"] == "DEAD||1.FZ" && Math.Abs((double)n["percent_change"]! - 20.0) < 1e-6), "Review base reaction delta");

        ViewCapture.Candidate one = new(1, "SAP2000 v27 - tower"), two = new(2, "SAP2000 v27 - (Untitled)");
        Check(ViewCapture.Pick([one, two], null, "C:/m/tower.sdb") == 1 && ViewCapture.Pick([one, two], 2, null) == 2, "Matching window");
        foreach (var (windows, pid, model) in new (ViewCapture.Candidate[], int?, string?)[]
            { ([], null, null), ([one, two], null, null), ([one, two], 2, "tower.sdb"), ([one, one with { Pid = 3 }], null, "tower.sdb") })
        {
            try { ViewCapture.Pick(windows, pid, model); }
            catch (CsiError e) when (e.Code == CsiErrorCode.API_UNSUPPORTED) { continue; }
            throw new Exception("Captured an ambiguous window");
        }
        using var image = new Bitmap(60, 60);
        Check(ViewCapture.Blank(image), "Blank image");
        using (var g = Graphics.FromImage(image)) g.FillRectangle(Brushes.Red, 0, 0, 30, 30);
        Check(!ViewCapture.Blank(image), "Rendered image");
        using var panes = new System.Drawing.Bitmap(400, 300);
        for (int y = 0; y < 300; y++) panes.SetPixel(250, y, System.Drawing.Color.Gray);
        panes.SetPixel(10, 100, System.Drawing.Color.Red);
        Check(ViewCapture.EmptyViews(panes), "Empty model views");
        panes.SetPixel(200, 150, System.Drawing.Color.Blue);
        Check(!ViewCapture.EmptyViews(panes), "Drawn model view");

        var bad = JsonNode.Parse("""{"topology":{"isolated_count":1,"component_count":2,"unsupported_components":[{}]},"combinations":{"issue_count":0}}""")!;
        Check(ModelReview.Structure(bad).Count() == 3 && ModelReview.Structure(JsonNode.Parse("""{"topology":{"component_count":1}}""")!).Count() == 0, "Structure notes");
        Check(ModelReview.Issues(JsonNode.Parse("""{"a":{"issues":["x","x"]},"issues":[],"floors":[{"issues":["y"]}]}""")).SequenceEqual(["x", "y"]), "Nested issues");
        var rows = ModelReview.Rows("SAP2000", JsonNode.Parse("""{"model_file":"C:\\Größe\\橋.sdb","present_units":"kN_m_C"}""")!.AsObject(), ["DEAD"],
            [new("inspect", "x", "", "failed", ["<b>"], null)]);
        string dir = ReportFiles.Write(folder, "review", "t", rows, new { rows }, true);
        Check(File.ReadAllText(Path.Combine(dir, "review.pdf")).Contains(@"\\u6A4B") && File.ReadAllText(Path.Combine(dir, "review.html")).Contains("&lt;b&gt;") &&
            File.ReadAllText(Path.Combine(dir, "review.html")).Contains("橋"), "Report text");
        Console.WriteLine("Review, overlap and capture checks passed.");
    }

    // The profile must stay small as the tool inventory grows, and discovery must follow the profile.
    internal static async Task Discovery(string folder)
    {
        foreach (var product in ProductConfig.All)
        {
            using var com = new CsiBridgeCom(product);
            async Task<(int Count, int Chars)> Size(HashSet<string>? allowed)
            {
                var server = new McpServer("size", "1", new() { AllowedToolNames = allowed });
                var docs = new CsiDocs(com.InstallDir, product);
                CsiBridgeTools.RegisterAll(server, com, docs);
                RvtStyleTools.RegisterAll(server, com, docs, new TargetSafety(folder), new ToolBaker());
                string list = (await server.HandleLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))!;
                return (server.Tools.Count, list.Length);
            }
            var full = await Size(null);
            foreach (var (name, allowed) in CSiBridge.Mcp.Program.ProfileTools)
            {
                var part = await Size(allowed);
                Check(part.Count < full.Count && part.Chars < full.Chars * (name == "minimal" ? 0.3 : 0.95), $"{product.Key} {name} {part} of {full}");
                Console.WriteLine($"{product.Key} {name}: {part.Count} tools, {part.Chars} of {full.Chars} schema characters");
            }
        }
    }

    internal static async Task Live(ProductConfig product, bool capture)
    {
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var temp = Directory.CreateTempSubdirectory("csix-review-");
        var server = new McpServer("review", "1");
        var docs = new CsiDocs(com.InstallDir, product);
        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, new TargetSafety(temp.FullName), new ToolBaker());
        async Task<JsonNode> Call(string name, object? input = null) => JsonSerializer.SerializeToNode(
            await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject()))!;
        string model = Path.Combine(temp.FullName, "reviewfixture" + product.FileExt), dead = "", lower = "";
        try
        {
            await com.Sta.RunAsync(() =>
            {
                com.Connect("start", null, Path.Combine(com.InstallDir, product.ProcessName + ".exe"), capture);
                com.Checked("InitializeNewModel", new object?[] { 6 });
                com.Checked("File.NewBlank");
                com.Checked("PropMaterial.SetMaterial", new object?[] { "S", 1 });
                com.Checked("PropMaterial.SetWeightAndMass", new object?[] { "S", 1, 77d });
                com.Checked("PropFrame.SetRectangle", new object?[] { "R", "S", 0.3, 0.2 });
                lower = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 0d, 0d, 0d, 0d, 3d, null, "R" }).Outputs["Name"]!;
                string foot = (string)com.Checked("FrameObj.GetPoints", new object?[] { lower }).Outputs["Point1"]!;
                com.Checked("PointObj.SetRestraint", new object?[] { foot, new[] { true, true, true, true, true, true } });
                dead = Engineering.Names(com, "LoadCases.GetNameList").First(n => n.Equals("DEAD", StringComparison.OrdinalIgnoreCase));
                com.Checked("File.Save", new Row { ["FileName"] = model });
                com.Checked("View.RefreshView");
                return true;
            });
            if (capture)
            {
                JsonNode shot;
                try { shot = await Call("capture_model_view", new { max_width = 1200 }); }
                catch (CsiError e) when (product.IsEtabs && e.Message.Contains("model views came back empty"))
                {
                    Console.WriteLine("ETABS returned empty model views and the tool reported it as unsupported.");
                    return;
                }
                Console.WriteLine($"Captured {shot["width"]}x{shot["height"]} {shot["title"]} {shot["path"]}");
                Check(File.Exists((string)shot["path"]!) && (int)shot["width"]! <= 1200, "Capture file");
                return;
            }
            try { await Call("capture_model_view"); throw new Exception("Captured a hidden session"); }
            catch (CsiError e) when (e.Code == CsiErrorCode.API_UNSUPPORTED) { }

            await Call("run_analysis", new { cases = new[] { dead }, confirm_execution = true });
            // 0.3 x 0.2 x 3 x 77 = 13.86 kN.
            object Request(double expected) => new { cases = new[] { dead }, units = "kN_m_C",
                references = new[] { new { @case = dead, column = "FZ", expected, tolerance = 0.001 } } };
            var review = await Call("review_model", Request(13.86));
            Console.WriteLine(review["steps"]!.ToJsonString());
            var steps = review["steps"]!.AsArray().ToDictionary(s => (string)s!["Tool"]! + (string)s["Subject"]!, s => (string)s!["Outcome"]!);
            Check(steps["get_model_profile"] == "ok" && steps["audit_structural_model"] == "ok" && steps["material_takeoff"] == "ok" &&
                steps["verify_analysis"] == "ok" && steps["get_critical_results"] == "ok", "Clean fixture");
            Check(review["files"]!.AsArray().All(f => new FileInfo((string)f!).Length > 500), "Report files");
            string html = File.ReadAllText((string)review["files"]![0]!);
            Check(html.Contains("13.86") && html.Contains("Base reactions") && html.Contains("Signed extremes"), "Report results");
            var wrong = await Call("review_model", Request(20));
            Check((string?)wrong["steps"]!.AsArray().Single(s => (string?)s!["Tool"] == "verify_analysis")!["Outcome"] == "failed", "Wrong reference must fail");
            var idle = await Call("review_model");
            Check((string?)idle["steps"]!.AsArray().Single(s => (string?)s!["Tool"] == "verify_analysis")!["Outcome"] == "skipped", "No cases");
            foreach (var r in new[] { review, wrong, idle }) Directory.Delete((string)r["directory"]!, true);

            // Partial overlap and an unsupported member must surface as attention.
            await Call("set_model_locked", new { locked = false, confirm_destructive = true });
            await com.Sta.RunAsync(() =>
            {
                com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 0d, 2d, 0d, 0d, 5d, null, "R" });
                return com.Checked("FrameObj.AddByCoord", new object?[] { 9d, 0d, 0d, 9d, 0d, 2d, null, "R" });
            });
            var takeoff = await Call("material_takeoff");
            Check((int)takeoff["overlap_count"]! == 1 && Math.Abs((double)takeoff["overlap_excess_length"]! - 1) < 1e-6 &&
                Math.Abs((double)takeoff["net_frame_length"]! - 7) < 1e-6 && Math.Abs((double)takeoff["totalLength"]! - 8) < 1e-6, "Live overlap " + takeoff);
            var view = await Call("render_frame_view", new { highlight = new[] { lower } });
            Check(((string)view["svg"]!).Contains("#d9480f"), "Live highlight");
            var after = await Call("review_model");
            foreach (var tool in new[] { "audit_structural_model", "material_takeoff" })
                Check((string?)after["steps"]!.AsArray().Single(s => (string?)s!["Tool"] == tool)!["Outcome"] == "attention", tool + " finding");
            Directory.Delete((string)after["directory"]!, true);
        }
        finally
        {
            if (com.IsConnected) await com.Sta.RunAsync(() => com.Disconnect(true));
        }
        temp.Delete(true);
    }
}
