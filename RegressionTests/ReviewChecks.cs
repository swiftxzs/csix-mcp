using System.Drawing;
using System.Globalization;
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

        // Overlays: deformed, force diagram (M3), and utilization
        var defOverlay = new StructuralTools.ViewOverlay("deformed", "DEAD",
            DeformedChords: new() { ["A"] = C("A", 0, 0, 0, 3.1, 0, 2.9), ["B"] = C("B", 0, 0, 2.9, 3.1, 0, 0) },
            MinValue: 0, MaxValue: 0.14, Scale: 10, Summary: "Deformed (DEAD)");
        string defSvg = StructuralTools.Draw(cross, "XZ", "m", null, null, null, defOverlay);
        Check(defSvg.Contains("stroke-dasharray") && defSvg.Contains("Deformed (DEAD)"), "Deformed SVG overlay");
        Check(StructuralTools.RenderPng(cross, "XZ", "m", null, null, null, defOverlay).Length > 500, "Deformed PNG overlay");

        var diagOverlay = new StructuralTools.ViewOverlay("M3", "DEAD",
            Diagrams: new() { ["A"] = [new(0, 10), new(0.3, 15), new(0.6, -20), new(1, 5)] },
            MinValue: -20, MaxValue: 15, Scale: 2.0, Summary: "M3 (DEAD)");
        string diagSvg = StructuralTools.Draw(cross, "XZ", "m", null, null, null, diagOverlay);
        Check(diagSvg.Contains("#1c7ed6") && diagSvg.Contains("#e03131") && diagSvg.Contains("M3 (DEAD)"), "M3 SVG diagram");
        Check(StructuralTools.RenderPng(cross, "XZ", "m", null, null, null, diagOverlay).Length > 500, "M3 PNG diagram");

        var utilOverlay = new StructuralTools.ViewOverlay("utilization", null,
            Ratios: new() { ["A"] = 1.15, ["B"] = 0.55 }, MinValue: 0.55, MaxValue: 1.15, Summary: "Utilization");
        string utilSvg = StructuralTools.Draw(cross, "XZ", "m", null, null, null, utilOverlay);
        Check(utilSvg.Contains("#c92a2a") && utilSvg.Contains("#2b8a3e"), "Utilization color scale");
        Check(StructuralTools.RenderPng(cross, "XZ", "m", null, null, null, utilOverlay).Length > 500, "Utilization PNG");

        // 3D polygon area vector, centroid & projected/local loads for 6-DOF live equilibrium
        var (vec, areaMag, cen) = RevisionTools.PolygonAreaAndCentroid([[0, 0, 0], [4, 0, 0], [4, 3, 4], [0, 3, 4]]);
        Check(Near(areaMag, 20) && Near(Math.Abs(vec[2]), 12) && Near(Math.Abs(vec[1]), 16) &&
            Near(cen[0], 2) && Near(cen[1], 1.5) && Near(cen[2], 2), $"3D polygon area/centroid {areaMag}");
        double[] fAcc = [0, 0, 0];
        Check(RevisionTools.AddDirectedForce(fAcc, 10, 5, 4, 0, 0, 4) && Near(fAcc[2], -20), "Gravity load");
        Check(RevisionTools.AddDirectedForce(fAcc, 11, 2, 5, 0, 0, 3) && Near(fAcc[2], -26), "Projected gravity load");
        Check(!RevisionTools.AddDirectedForce(fAcc, 1, 1, 1, 1, 1, 1), "Reject local direction without axes");
        // Row-major and column-major transformation matrices for e1 = (0, 1, 0)
        var rowAxes = RevisionTools.ResolveLocalFrameAxes([0, 1, 0, -1, 0, 0, 0, 0, 1], [0, 1, 0]);
        var colAxes = RevisionTools.ResolveLocalFrameAxes([0, -1, 0, 1, 0, 0, 0, 0, 1], [0, 1, 0]);
        Check(rowAxes != null && Near(rowAxes[1][0], -1) && colAxes != null && Near(colAxes[1][0], -1), "Self-verifying local frame axes");
        Check(RevisionTools.ResolveLocalFrameAxes([1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 1, 0]) == null, "Reject mismatched axis 1");

        // Unified csi-all registration recognized by configuration_doctor
        var uniHome = Path.Combine(folder, "uni-home");
        Directory.CreateDirectory(Path.Combine(uniHome, ".codex"));
        var fakeExe = Environment.ProcessPath!;
        File.WriteAllText(Path.Combine(uniHome, ".codex", "config.toml"),
            $"[mcp_servers.csi-all]\ncommand = \"{fakeExe.Replace("\\", "\\\\")}\"\nargs = [\"--product\",\"all\",\"--profile\",\"compact\",\"--tool-timeout-sec\",\"300\"]\ntool_timeout_sec = 600\n");
        File.WriteAllText(Path.Combine(uniHome, ".claude.json"),
            JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["csi-all"] = new { type = "stdio", command = fakeExe, args = new[] { "--product", "all", "--profile", "compact", "--tool-timeout-sec", "300" } } } }));
        var uniDoc = JsonSerializer.SerializeToNode(ConfigurationDoctor.Inspect(300, uniHome, Path.Combine(uniHome, "Local")))!;
        var uniClients = uniDoc["clients"]!.AsArray();
        Check(uniClients.Count == 2 && uniClients.All(c => (string?)c!["product"] == "all"), "Doctor recognizes unified csi-all clients");
        Check(!uniDoc["errors"]!.AsArray().Any(e => ((string?)e ?? "").Contains("Codex csibridge:") || ((string?)e ?? "").Contains("Claude Code etabs:")),
            "Doctor should not require per-product entries when csi-all is present");

        // Doctor recognizes optional Claude Desktop, Cursor, and VS Code entries
        var extHome = Path.Combine(folder, "ext-clients-home");
        Directory.CreateDirectory(Path.Combine(extHome, ".codex"));
        Directory.CreateDirectory(Path.Combine(extHome, ".cursor"));
        Directory.CreateDirectory(Path.Combine(extHome, "Roaming", "Claude"));
        Directory.CreateDirectory(Path.Combine(extHome, "Roaming", "Code", "User"));
        File.WriteAllText(Path.Combine(extHome, ".codex", "config.toml"),
            $"[mcp_servers.csi-all]\ncommand = \"{fakeExe.Replace("\\", "\\\\")}\"\nargs = [\"--product\",\"all\",\"--profile\",\"compact\",\"--tool-timeout-sec\",\"300\"]\ntool_timeout_sec = 600\n");
        File.WriteAllText(Path.Combine(extHome, ".claude.json"),
            JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["csi-all"] = new { type = "stdio", command = fakeExe, args = new[] { "--product", "all", "--profile", "compact", "--tool-timeout-sec", "300" } } } }));
        File.WriteAllText(Path.Combine(extHome, "Roaming", "Claude", "claude_desktop_config.json"),
            JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["csix-all"] = new { command = fakeExe, args = new[] { "--product", "all", "--profile", "compact", "--tool-timeout-sec", "300" } } } }));
        File.WriteAllText(Path.Combine(extHome, ".cursor", "mcp.json"),
            JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["csix-all"] = new { command = fakeExe, args = new[] { "--product", "all", "--profile", "compact", "--tool-timeout-sec", "300" } } } }));
        File.WriteAllText(Path.Combine(extHome, "Roaming", "Code", "User", "mcp.json"),
            JsonSerializer.Serialize(new { servers = new Dictionary<string, object> { ["csix-all"] = new { type = "stdio", command = fakeExe, args = new[] { "--product", "all", "--profile", "compact", "--tool-timeout-sec", "300" } } } }));
        var extDoc = JsonSerializer.SerializeToNode(ConfigurationDoctor.Inspect(300, extHome, Path.Combine(extHome, "Local"), Path.Combine(extHome, "Roaming")))!;
        var extNames = extDoc["clients"]!.AsArray().Select(c => (string?)c!["client"]).ToHashSet();
        Check(extNames.SetEquals(["Codex", "Claude Code", "Claude Desktop", "Cursor", "VS Code"]),
            $"Doctor should recognize Claude Desktop, Cursor, and VS Code, got: {string.Join(", ", extNames)}");

        // Invariant-culture numeric conversion under a comma-decimal locale (id-ID)
        var savedCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("id-ID");
            Check(Near((double)CsiBridgeCom.ConvertArg("1.5", typeof(double))!, 1.5), "ConvertArg double under comma locale");
            Check((string)CsiBridgeCom.ConvertArg(1.5, typeof(string))! == "1.5", "ConvertArg string under comma locale");
        }
        finally { CultureInfo.CurrentCulture = savedCulture; }

        // Dynamic ModelReview progress stage totals
        Check(ModelReview.PlannedStageCount(isBridge: false, isEtabs: true, caseCount: 0, bridgeCount: 0) == 4, "ETABS 0-case stages");
        Check(ModelReview.PlannedStageCount(isBridge: false, isEtabs: true, caseCount: 3, bridgeCount: 0) == 12, "ETABS 3-case stages");
        Check(ModelReview.PlannedStageCount(isBridge: true, isEtabs: false, caseCount: 2, bridgeCount: 15) == 16, "CSiBridge capped 10-bridge stages");
        Check(ModelReview.PlannedStageCount(isBridge: false, isEtabs: false, caseCount: 1, bridgeCount: 0) == 7, "SAP2000 1-case stages");

        // MCP initialize includes non-empty product-aware instructions
        var initServer = new McpServer("csi-etabs-mcp", "3.2.2", new McpServerOptions { ReadOnlyMode = true, ProductDisplayName = "ETABS" });
        var initReply = initServer.HandleLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""").GetAwaiter().GetResult()!;
        var initInstr = (string?)JsonNode.Parse(initReply)!["result"]!["instructions"];
        Check(!string.IsNullOrWhiteSpace(initInstr) && initInstr.Contains("ETABS") && initInstr.Contains("--read-only"),
            $"Unexpected initialize instructions: {initInstr}");

        // CsiDocs dynamic product routing
        var docsA = new CsiDocs("C:\\nonexistent\\a", ProductConfig.CSiBridge, folder);
        var docsB = docsA.ForProduct("C:\\nonexistent\\b", ProductConfig.ETABS);
        Check(ReferenceEquals(docsA, docsA.ForProduct("C:\\nonexistent\\a", ProductConfig.CSiBridge)) && !ReferenceEquals(docsA, docsB),
            "CsiDocs.ForProduct caches and switches per product");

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
        var allEt = ConfigurationDoctor.FindAllSettingsFiles(ProductConfig.ETABS, fakeLocal);
        Check(allEt.Length == 2 && allEt[0].Major == 23 && allEt[1].Major == 22, "Multi-version settings discovery");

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
        var multiSheets = new Dictionary<string, List<string[]>>
        {
            ["Summary"] = rows,
            ["Metrics"] = [["Label", "Value", "Code"], ["Force", "13.86", "001"]]
        };
        string dir = ReportFiles.Write(folder, "review", "t", rows, new { rows }, true, multiSheets, svg);
        Check(File.ReadAllText(Path.Combine(dir, "review.pdf")).Contains(@"\\u6A4B") && File.ReadAllText(Path.Combine(dir, "review.html")).Contains("&lt;b&gt;") &&
            File.ReadAllText(Path.Combine(dir, "review.html")).Contains("橋") && File.ReadAllText(Path.Combine(dir, "review.html")).Contains("<svg"), "Report text and SVG");
        using (var xz = System.IO.Compression.ZipFile.OpenRead(Path.Combine(dir, "review.xlsx")))
        {
            using var s2 = new StreamReader(xz.GetEntry("xl/worksheets/sheet2.xml")!.Open());
            string xml2 = s2.ReadToEnd();
            Check(xml2.Contains("<c t='n'><v>13.86</v></c>") && xml2.Contains("<t>001</t>"), "Excel numeric cell and leading-zero preservation");
        }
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
            if (product.IsEtabs)
            {
                var etServer = new McpServer("et", "1");
                var etDocs = new CsiDocs(com.InstallDir, product);
                CsiBridgeTools.RegisterAll(etServer, com, etDocs);
                RvtStyleTools.RegisterAll(etServer, com, etDocs, new TargetSafety(folder), new ToolBaker());
                Check(etServer.TryGetTool("save_checkpoint", out var cp) && cp.Description.Contains(".edb") && !cp.Description.Contains("CSiBridge"),
                    "Product-aware checkpoint description for ETABS");
            }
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

    internal static async Task LiveV32(string target)
    {
        if (target == "sap2000") { await LiveV32Sap2000(); return; }
        if (target == "etabs") { await LiveV32Etabs(); return; }
        if (target == "csibridge-plugin") { await LiveV32PluginConcurrency(); return; }
        throw new ArgumentException("Use sap2000, etabs, or csibridge-plugin");
    }

    static async Task LiveV32Sap2000()
    {
        var product = ProductConfig.SAP2000;
        var settingsPath = ConfigurationDoctor.FindSettingsFile(product);
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var temp = Directory.CreateTempSubdirectory("csix-v32-sap-");
        var server = new McpServer("v32-sap", "1", new() { ProductDisplayName = "SAP2000" });
        var docs = new CsiDocs(com.InstallDir, product);
        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, new TargetSafety(temp.FullName), new ToolBaker());
        async Task<JsonNode> Call(string name, object? input = null)
        {
            var raw = await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject());
            return JsonSerializer.SerializeToNode(raw is McpRichResult rich ? rich.Data : raw)!;
        }
        async Task<McpRichResult> CallRich(string name, object? input = null) =>
            (McpRichResult)(await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject()))!;

        var reviewDirs = new List<string>();
        try
        {
            string model = Path.Combine(temp.FullName, "eq_frame_slab.sdb");
            string dead = "", topJ1 = "";
            await com.Sta.RunAsync(() =>
            {
                com.Connect("start", null, Path.Combine(com.InstallDir, product.ProcessName + ".exe"), false);
                com.Checked("InitializeNewModel", new object?[] { 6 }); // kN_m_C
                com.Checked("File.NewBlank");
                com.Checked("PropMaterial.SetMaterial", new object?[] { "STEEL", 1 });
                com.Checked("PropMaterial.SetWeightAndMass", new object?[] { "STEEL", 1, 77d });
                com.Checked("PropMaterial.SetMaterial", new object?[] { "CONC", 2 });
                com.Checked("PropMaterial.SetWeightAndMass", new object?[] { "CONC", 1, 24d });
                com.Checked("PropFrame.SetRectangle", new object?[] { "B1", "STEEL", 0.3, 0.2 });
                com.Checked("PropArea.SetShell_1", new object?[] { "SLAB", 1, false, "CONC", 0d, 0.2, 0.2 });

                // 4m x 3m bay, 3m high
                var c1 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 0d, 0d, 0d, 0d, 3d, null, "B1" }).Outputs["Name"]!;
                var c2 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 0d, 0d, 4d, 0d, 3d, null, "B1" }).Outputs["Name"]!;
                var c3 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 3d, 0d, 4d, 3d, 3d, null, "B1" }).Outputs["Name"]!;
                var c4 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 3d, 0d, 0d, 3d, 3d, null, "B1" }).Outputs["Name"]!;
                var b1 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 0d, 3d, 4d, 0d, 3d, null, "B1" }).Outputs["Name"]!;
                var b2 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 0d, 3d, 4d, 3d, 3d, null, "B1" }).Outputs["Name"]!;
                var b3 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 3d, 3d, 0d, 3d, 3d, null, "B1" }).Outputs["Name"]!;
                var b4 = (string)com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 3d, 3d, 0d, 0d, 3d, null, "B1" }).Outputs["Name"]!;
                foreach (var col in new[] { c1, c2, c3, c4 })
                {
                    string basePt = (string)com.Checked("FrameObj.GetPoints", new object?[] { col }).Outputs["Point1"]!;
                    com.Checked("PointObj.SetRestraint", new object?[] { basePt, new[] { true, true, true, true, true, true } });
                }
                topJ1 = (string)com.Checked("FrameObj.GetPoints", new object?[] { c1 }).Outputs["Point2"]!;
                var slab = (string)com.Checked("AreaObj.AddByCoord", new object?[] { 4, new[] { 0d, 4d, 4d, 0d }, new[] { 0d, 0d, 3d, 3d }, new[] { 3d, 3d, 3d, 3d }, null, "SLAB" }).Outputs["Name"]!;

                dead = Engineering.Names(com, "LoadCases.GetNameList").First(n => n.Equals("DEAD", StringComparison.OrdinalIgnoreCase));
                // Exercise all live 6-DOF load types on DEAD:
                // - joint force (FX=15) + concentrated moment (MY=8)
                // - frame distributed gravity (10 kN/m on b1)
                // - frame trapezoidal LOCAL-2 load (6..14 kN/m on b3, testing GetTransformationMatrix + trapezoidal moment integral)
                // - frame point gravity (12 kN at 0.5 on b2)
                // - area uniform gravity (5 kN/m2 on 12 m2 slab)
                // - frame & area self-weight
                com.Checked("PointObj.SetLoadForce", new object?[] { topJ1, dead, new[] { 15d, 0d, 0d, 0d, 8d, 0d } });
                com.Checked("FrameObj.SetLoadDistributed", new object?[] { b1, dead, 1, 10, 0d, 1d, 10d, 10d });
                com.Checked("FrameObj.SetLoadDistributed", new object?[] { b3, dead, 1, 2, 0.25, 0.75, 6d, 14d, "Local" });
                com.Checked("FrameObj.SetLoadPoint", new object?[] { b2, dead, 1, 10, 0.5, 12d });
                com.Checked("AreaObj.SetLoadUniform", new object?[] { slab, dead, 5d, 10 });
                com.Checked("File.Save", new Row { ["FileName"] = model });
                return true;
            });

            await Call("run_analysis", new { cases = new[] { dead }, confirm_execution = true });

            // 1. Live 6-DOF equilibrium (forces + moments + local-axis frame load)
            var eq = await Call("check_equilibrium", new { @case = dead, from_model = true, force_tolerance = 0.05, moment_tolerance = 0.05 });
            Console.WriteLine("SAP2000 live 6-DOF equilibrium: " + eq.ToJsonString());
            Check((string?)eq["assessment"] == "balanced" && (string?)eq["inventory_status"] == "supported_sources_complete" &&
                eq["supported_sources"]!.AsArray().Any(s => ((string?)s ?? "").StartsWith("frame_local_loads")) &&
                eq["moment_residual"]!.AsArray().All(v => Math.Abs((double)v!) < 0.05),
                $"Expected balanced 6-DOF live equilibrium, got {eq}");

            // 2. render_frame_view with areas, supports, PNG MCP image, and deformed / M3 / V2 overlays
            var richBase = await CallRich("render_frame_view", new { plane = "XZ", include_areas = true, include_supports = true, include_image = true });
            var baseData = JsonSerializer.SerializeToNode(richBase.Data)!;
            Check(richBase.Images.Count == 1 && Convert.FromBase64String(richBase.Images[0].Base64Data).Length > 1000 &&
                (int)baseData["areas_drawn"]! == 1 && (int)baseData["supports_drawn"]! == 4, "SAP2000 render areas/supports/PNG");

            foreach (var ov in new[] { "deformed", "M3", "V2" })
            {
                var richOv = await CallRich("render_frame_view", new { plane = "XZ", overlay = ov, @case = dead, include_supports = true, include_image = true });
                var ovData = JsonSerializer.SerializeToNode(richOv.Data)!;
                Console.WriteLine($"SAP2000 overlay {ov}: {ovData["overlay"]}");
                Check(richOv.Images.Count == 1 && ovData["overlay"]?["Summary"] != null, $"Overlay {ov} failed");
            }

            // 3. Two review_model runs + rich HTML/XLSX checks + direct review.json diff
            var rev1 = await Call("review_model", new { cases = new[] { dead } });
            reviewDirs.Add((string)rev1["directory"]!);
            string html1 = File.ReadAllText(Path.Combine((string)rev1["directory"]!, "review.html"));
            Check(html1.Contains("<svg") && html1.Contains("badge"), "Rich HTML with embedded SVG");
            using (var xz = System.IO.Compression.ZipFile.OpenRead(Path.Combine((string)rev1["directory"]!, "review.xlsx")))
                Check(xz.GetEntry("xl/worksheets/sheet2.xml") != null && xz.GetEntry("xl/worksheets/sheet3.xml") != null, "Multi-sheet review.xlsx");

            await Call("set_model_locked", new { locked = false, confirm_destructive = true });
            await com.Sta.RunAsync(() =>
            {
                com.Checked("PointObj.SetLoadForce", new object?[] { topJ1, dead, new[] { 25d, 0d, 0d, 0d, 0d, 0d }, true });
                return com.Checked("File.Save", new Row { ["FileName"] = model });
            });
            await Call("run_analysis", new { cases = new[] { dead }, confirm_execution = true });
            var rev2 = await Call("review_model", new { cases = new[] { dead } });
            reviewDirs.Add((string)rev2["directory"]!);
            var diff = await Call("compare_analysis_results", new
            {
                before_review_path = Path.Combine((string)rev1["directory"]!, "review.json"),
                after_review_path = Path.Combine((string)rev2["directory"]!, "review.json"),
                absolute = 0.01
            });
            Console.WriteLine("SAP2000 review diff: " + diff.ToJsonString());
            Check(diff["numeric_changes"]!.AsArray().Any(c => ((string?)c!["metric"] ?? "").Contains("FX") && Math.Abs((double)c["delta"]! + 10.0) < 0.05),
                "Review diff must detect -10 kN FX reaction delta");

            // 4. Hidden disconnect & RegistrationGuard live check
            var disc = await com.Sta.RunAsync(() => com.Disconnect(true));
            Console.WriteLine("SAP2000 hidden disconnect: " + JsonSerializer.Serialize(disc));
            if (settingsPath != null && File.Exists(settingsPath))
            {
                var st = ConfigurationDoctor.CheckPlugin(settingsPath, product);
                Check(st.registered && st.visible, $"SAP2000 plugin lost after hidden close: {st}");
                Console.WriteLine($"SAP2000 RegistrationGuard verified: registered={st.registered}, visible={st.visible}, version={st.version}");
            }
        }
        finally
        {
            if (com.IsConnected) await com.Sta.RunAsync(() => com.Disconnect(true));
            foreach (var d in reviewDirs) try { Directory.Delete(d, true); } catch { }
            try { temp.Delete(true); } catch { }
        }
    }

    static async Task LiveV32Etabs()
    {
        var product = ProductConfig.ETABS;
        var settingsPath = ConfigurationDoctor.FindSettingsFile(product);
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var temp = Directory.CreateTempSubdirectory("csix-v32-etabs-");
        var server = new McpServer("v32-etabs", "1", new() { ProductDisplayName = "ETABS" });
        var docs = new CsiDocs(com.InstallDir, product);
        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, new TargetSafety(temp.FullName), new ToolBaker());
        async Task<JsonNode> Call(string name, object? input = null)
        {
            var raw = await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject());
            return JsonSerializer.SerializeToNode(raw is McpRichResult rich ? rich.Data : raw)!;
        }
        async Task<McpRichResult> CallRich(string name, object? input = null) =>
            (McpRichResult)(await server.InvokeToolInternalAsync(name, JsonSerializer.SerializeToNode(input ?? new { })!.AsObject()))!;

        try
        {
            string model = Path.Combine(temp.FullName, "etabs_v32.edb");
            await com.Sta.RunAsync(() =>
            {
                com.Connect("start", null, Path.Combine(com.InstallDir, product.ProcessName + ".exe"), true); // Visible for WGC capture!
                com.Checked("InitializeNewModel", new object?[] { 6 });
                com.Checked("File.NewGridOnly", new object?[] { 2, 3.0, 3.0, 2, 2, 4.0, 4.0 });
                com.Checked("PropMaterial.SetMaterial", new object?[] { "S", 1 });
                com.Checked("PropMaterial.SetWeightAndMass", new object?[] { "S", 1, 77d });
                com.Checked("PropFrame.SetRectangle", new object?[] { "C1", "S", 0.3, 0.3 });
                // 2-story 3D frame (2x2 columns + beams)
                var cols = new List<string>();
                foreach (double x in new[] { 0d, 4d })
                foreach (double y in new[] { 0d, 4d })
                {
                    cols.Add((string)com.Checked("FrameObj.AddByCoord", new object?[] { x, y, 0d, x, y, 3d, null, "C1" }).Outputs["Name"]!);
                    com.Checked("FrameObj.AddByCoord", new object?[] { x, y, 3d, x, y, 6d, null, "C1" });
                }
                foreach (double z in new[] { 3d, 6d })
                {
                    com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 0d, z, 4d, 0d, z, null, "C1" });
                    com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 0d, z, 4d, 4d, z, null, "C1" });
                    com.Checked("FrameObj.AddByCoord", new object?[] { 4d, 4d, z, 0d, 4d, z, null, "C1" });
                    com.Checked("FrameObj.AddByCoord", new object?[] { 0d, 4d, z, 0d, 0d, z, null, "C1" });
                }
                foreach (var c in cols)
                {
                    string foot = (string)com.Checked("FrameObj.GetPoints", new object?[] { c }).Outputs["Point1"]!;
                    com.Checked("PointObj.SetRestraint", new object?[] { foot, new[] { true, true, true, true, true, true } });
                }
                com.Checked("LoadPatterns.Add", new object?[] { "WIND", 6, 0d, true });
                // Apply asymmetric lateral load on top corner to trigger torsion + drift
                var topPt = Engineering.Names(com, "PointObj.GetNameList").First(p =>
                {
                    var o = com.Checked("PointObj.GetCoordCartesian", new object?[] { p }).Outputs;
                    return Math.Abs(Convert.ToDouble(o["Z"]) - 6.0) < 0.01 && Math.Abs(Convert.ToDouble(o["X"])) < 0.01 && Math.Abs(Convert.ToDouble(o["Y"])) < 0.01;
                });
                com.Checked("PointObj.SetLoadForce", new object?[] { topPt, "WIND", new[] { 100d, 0d, 0d, 0d, 0d, 0d } });
                com.Checked("File.Save", new Row { ["FileName"] = model });
                com.Checked("View.RefreshView");
                return true;
            });

            // Wait briefly for ETABS viewport to finish painting, then test WGC capture!
            await Task.Delay(1500);
            try
            {
                var shot = await CallRich("capture_model_view", new { max_width = 1200, include_image = true });
                var sData = JsonSerializer.SerializeToNode(shot.Data)!;
                Console.WriteLine($"ETABS capture_model_view SUCCEEDED via {sData["capture_method"]} ({sData["width"]}x{sData["height"]}), image block={shot.Images.Count}");
                Check(shot.Images.Count == 1 && File.Exists((string)sData["path"]!), "ETABS capture PNG & image block");
                try { File.Delete((string)sData["path"]!); } catch { }
            }
            catch (CsiError e) when (e.Code == CsiErrorCode.API_UNSUPPORTED)
            {
                Console.WriteLine($"ETABS capture_model_view reported unsupported: {e.Message}");
            }

            await Call("run_analysis", new { cases = new[] { "WIND" }, confirm_execution = true });
            var storyAudit = await Call("audit_story_results", new { @case = "WIND", direction = "X", standard = "ASCE7-22", allowable_drift = 0.0005 });
            Console.WriteLine("ETABS screening: " + storyAudit["screening"]?.ToJsonString());
            Check(storyAudit["screening"]?["checks_performed"]?.AsArray().Count >= 3, "ETABS ASCE7-22 screening performed");

            var eq = await Call("check_equilibrium", new { @case = "WIND", from_model = true, force_tolerance = 0.05 });
            Console.WriteLine("ETABS live equilibrium: " + eq.ToJsonString());
            Check((string?)eq["assessment"] == "balanced", $"ETABS WIND equilibrium failed: {eq}");

            var richView = await CallRich("render_frame_view", new { plane = "XZ", overlay = "deformed", @case = "WIND", include_supports = true, include_image = true });
            Console.WriteLine("ETABS deformed view: " + JsonSerializer.SerializeToNode(richView.Data)!["overlay"]);
            Check(richView.Images.Count == 1, "ETABS deformed PNG image block");

            var disc = await com.Sta.RunAsync(() => com.Disconnect(true));
            Console.WriteLine("ETABS disconnect: " + JsonSerializer.Serialize(disc));
            if (settingsPath != null && File.Exists(settingsPath))
            {
                var st = ConfigurationDoctor.CheckPlugin(settingsPath, product);
                Check(st.registered && st.visible, $"ETABS plugin lost after close: {st}");
                Console.WriteLine($"ETABS RegistrationGuard verified: registered={st.registered}, visible={st.visible}, version={st.version}");
            }
        }
        finally
        {
            if (com.IsConnected) await com.Sta.RunAsync(() => com.Disconnect(true));
            try { temp.Delete(true); } catch { }
        }
    }

    static async Task LiveV32PluginConcurrency()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "install.ps1"))) dir = dir.Parent;
        var repo = dir!.FullName;
        var pluginTestsProj = Path.Combine(repo, "PluginTests", "PluginTests.csproj");
        var build = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", $"build \"{pluginTestsProj}\" -c Release --nologo -v minimal")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        build.WaitForExit(60000);
        if (build.ExitCode != 0) throw new Exception("PluginTests build failed: " + build.StandardOutput.ReadToEnd() + build.StandardError.ReadToEnd());

        using var probe = new CsiBridgeCom(ProductConfig.CSiBridge);
        if (!probe.IsAvailable) throw new Exception(probe.InitError);
        var hostExe = Path.Combine(repo, "PluginTests", "bin", "Release", "net8.0-windows", "PluginTests.exe");
        using var host = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(hostExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { probe.InstallDir }
        })!;
        try
        {
            Console.WriteLine($"Waiting for PluginTests PID {host.Id}...");
            var readyLine = await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(90));
            Console.WriteLine($"PluginTests stdout: '{readyLine}'");
            Check(readyLine == "PLUGIN_READY", $"Plugin host failed to start: {readyLine}");

            // Connect TWO gateways concurrently over the SAME named pipe!
            using var c1 = new CsiBridgeCom(ProductConfig.CSiBridge);
            using var c2 = new CsiBridgeCom(ProductConfig.CSiBridge);
            Console.WriteLine("Attaching client 1...");
            var s1 = await c1.Sta.RunAsync(() => c1.Connect("attach", host.Id), TimeSpan.FromSeconds(25));
            Console.WriteLine($"Plugin client 1: transport={s1["transport"]}, plugin_version={s1.GetValueOrDefault("plugin_version")}");
            Console.WriteLine("Attaching client 2...");
            var s2 = await c2.Sta.RunAsync(() => c2.Connect("attach", host.Id), TimeSpan.FromSeconds(25));
            Console.WriteLine($"Plugin client 2: transport={s2["transport"]}, plugin_version={s2.GetValueOrDefault("plugin_version")}");
            Check((string?)s1["transport"] == "in-process-pipe" && (string?)s2["transport"] == "in-process-pipe", "Both clients must connect via in-process-pipe simultaneously");
            Check(!string.IsNullOrWhiteSpace(s1.GetValueOrDefault("plugin_version")?.ToString()), "Plugin version reported in status");

            // Run concurrent calls across both clients simultaneously
            var t1 = c1.Sta.RunAsync(() => c1.GetPresentUnitsName(), TimeSpan.FromSeconds(15));
            var t2 = c2.Sta.RunAsync(() => c2.GetPresentUnitsName(), TimeSpan.FromSeconds(15));
            var results = await Task.WhenAll(t1, t2);
            Check(results[0] == "kN_m_C" && results[1] == "kN_m_C", "Concurrent pipe calls returned expected units");

            // Check configuration_doctor sees active_plugins with PID and version
            var doc = JsonSerializer.SerializeToNode(ConfigurationDoctor.Inspect(300))!;
            var livePlugins = doc["active_plugins"]!.AsArray();
            Console.WriteLine("Doctor active_plugins: " + livePlugins.ToJsonString());
            Check(livePlugins.Any(p => (int?)p!["pid"] == host.Id && (string?)p["product"] == "csibridge" && (string?)p["version"] != "unknown"),
                "Doctor must detect active plugin PID and version");

            await c1.Sta.RunAsync(() => c1.Disconnect(false), TimeSpan.FromSeconds(10));
            await c2.Sta.RunAsync(() => c2.Disconnect(false), TimeSpan.FromSeconds(10));
            await host.StandardInput.WriteLineAsync("stop");
            host.WaitForExit(30000);
            Check(host.HasExited && host.ExitCode == 0, $"Plugin host exited cleanly (code {host.ExitCode})");
        }
        finally
        {
            if (!host.HasExited) try { host.Kill(true); } catch { }
        }
    }
}
