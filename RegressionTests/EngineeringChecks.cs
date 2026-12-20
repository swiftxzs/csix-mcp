using CSiBridge.Mcp;
using Csix.Transport;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class EngineeringChecks
{
    static void BatchChecks()
    {
        static void Reject(Action action)
        {
            try { action(); }
            catch (CsiError) { return; }
            throw new Exception("Expected unsafe batch to be rejected");
        }
        BridgeBatches.Member[] graph = [new("Group","Child","Combo","1","Envelope"),
            new("Child","DEAD","Static","1,25","Linear"),new("Unused","Wind","Static","1","Linear")];
        BridgeBatches.Demand[] sets = [new("Flex","A","Group"),new("Flex","B","Child"),new("Stress","A","Child")];
        var plan = BridgeBatches.Plan(sets, graph, 1);
        Check(plan.Length == 2 && plan[0].Keep.SetEquals(["Group","Child"]) &&
            plan[1].Keep.SetEquals(["Child"]) && plan.All(p => p.Demands.Length == 2) &&
            plan.SelectMany(p => p.Demands).ToHashSet().SetEquals(sets), "Batch dependencies and service coverage");
        var many = Enumerable.Range(1,48).Select(i => new BridgeBatches.Demand("Flex", i.ToString(), "Group")).ToArray();
        Check(BridgeBatches.Plan(many, graph, 8) is { Length: 6 } parts &&
            parts.All(p => p.Demands.Length == 8), "Precast partition size");
        Reject(() => BridgeBatches.Plan(sets, [graph[0]], 1));
        Reject(() => BridgeBatches.Plan(sets, [graph[0],new("Child","Group","Combo","1","Envelope")], 1));
        Reject(() => BridgeBatches.Plan([..sets,sets[0]], graph, 1));
        Reject(() => BridgeBatches.Plan(sets, graph, 0));
        HashSet<BridgeBatches.Cut> cuts = [new("12","Before"),new("12","After")];
        Dictionary<string,object?> Row(string side, string code = "0") => new()
            { ["Station"]="12",["Location"]=side,["Status"]=code,["DesReqName"]="Flex" };
        BridgeBatches.ValidateCoverage([Row("Before"), Row("After")], ["Flex"], cuts, true);
        Reject(() => BridgeBatches.ValidateCoverage([Row("Before"),Row("Before")], ["Flex"], cuts, true));
        Reject(() => BridgeBatches.ValidateCoverage([Row("Before"),Row("After","53")], ["Flex"], cuts, true));
        Reject(() => BridgeBatches.ValidateCoverage([Row("Before")], ["Flex"], cuts, false));
    }

    // No vendor helper, process, model file or license. Exercise the same reflection and STA path.
    private interface IAnalysis
    {
        int GetRunCaseFlag(ref int NumberItems, ref string[] CaseName, ref bool[] Run);
        int SetRunCaseFlag(string Name, bool Run, bool All = false);
        int RunAnalysis();
        int GetCaseStatus(ref int NumberItems, ref string[] CaseName, ref int[] Status);
    }

    private interface ISelection
    {
        int GetCaseSelectedForOutput(string Name, ref bool Selected);
        int GetComboSelectedForOutput(string Name, ref bool Selected);
        int DeselectAllCasesAndCombosForOutput();
        int SetCaseSelectedForOutput(string Name);
    }

    private interface IResults
    {
        ISelection Setup { get; }
        int BaseReact(ref int NumberResults, ref string[] LoadCase, ref double[] FZ);
    }

    private interface IInventory
    {
        int GetNameList(ref int NumberNames, ref string[] Name);
        int GetBridgeObjectsWithPendingChanges(ref int NumberNames, ref string[] Name);
        int Count();
        IInventory BridgeObject { get; }
        IInventory LayoutLine { get; }
        IInventory DeckSection { get; }
        IInventory Lane { get; }
    }

    private interface IFile
    {
        int Save(string FileName = "");
    }

    private sealed class Model : IFile, IAnalysis, ISelection, IResults, IInventory
    {
        public IFile File => this;
        public string? Saved;
        public int Save(string FileName = "") { Saved = FileName; return 0; }
        public IAnalysis Analyze => this;
        public IResults Results => this;
        public ISelection Setup => this;
        public IInventory BridgeModeler_1 => this;
        public IInventory BridgeObject => this;
        public IInventory LayoutLine => this;
        public IInventory DeckSection => this;
        public IInventory Lane => this;
        public IInventory PointObj => this;
        public IInventory FrameObj => this;
        public IInventory AreaObj => this;
        public IInventory PropMaterial => this;
        public IInventory PropFrame => this;
        public IInventory LoadCases => this;
        public int Count() => 1;
        public IInventory LoadPatterns => this;
        public IInventory RespCombo => this;
        public int GetNameList(ref int NumberNames, ref string[] Name)
        {
            NumberNames = 1;
            Name = ["P"];
            return 0;
        }
        public int GetBridgeObjectsWithPendingChanges(ref int NumberNames, ref string[] Name)
        {
            NumberNames = 0;
            Name = [""];
            return 0;
        }
        public bool Selected;
        public int GetCaseSelectedForOutput(string Name, ref bool Selected) { Selected = this.Selected; return 0; }
        public int GetComboSelectedForOutput(string Name, ref bool Selected) { Selected = false; return 0; }
        public int Selections;
        public int DeselectAllCasesAndCombosForOutput() { Selections++; Selected = false; return 0; }
        public int SetCaseSelectedForOutput(string Name) { Selected = true; return Name == "P" ? 0 : 1; }
        public int BaseReact(ref int NumberResults, ref string[] LoadCase, ref double[] FZ)
        {
            NumberResults = 1;
            LoadCase = ["P"];
            FZ = [80];
            return 0;
        }
        public bool IgnoreFlags, Enabled;
        public int SolverCalls;
        public int GetRunCaseFlag(ref int NumberItems, ref string[] CaseName, ref bool[] Run)
        {
            NumberItems = 1;
            CaseName = ["P"];
            Run = [Enabled];
            return 0;
        }
        public int SetRunCaseFlag(string Name, bool Run, bool All = false)
        {
            if (All || Name != "P") return 1;
            if (!IgnoreFlags) Enabled = Run;
            return 0;
        }
        public int RunAnalysis() { SolverCalls++; return 0; }
        public int GetCaseStatus(ref int NumberItems, ref string[] CaseName, ref int[] Status)
        {
            NumberItems = 1;
            CaseName = ["P"];
            Status = [4];
            return 0;
        }
        public int Units = 6, Writes;
        public int GetVersion(ref string Version) { Version = "fixture"; return 0; }
        public int GetDatabaseUnits() => 6;
        public int GetPresentUnits() => Units;
        public bool Locked;
        public bool GetModelIsLocked() => Locked;
        public string? Filename = "";
        public string? GetModelFilename() => Filename;
        public int SetPresentUnits(int Units) { this.Units = Units; Writes++; return 0; }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Reject(Action call)
    {
        try { call(); }
        catch (Exception ex) when (ex is ArgumentException or CsiError) { return; }
        throw new Exception("Invalid input accepted");
    }

    public static async Task Run(string root)
    {
        Check(CsiBridgeTools.TryNumber("1,25",out double decimalValue) && decimalValue==1.25 &&
            !CsiBridgeTools.TryNumber("1,2.3",out _) && CsiBridgeTools.CsvEscape("=1+1") == "'=1+1" &&
            CsiBridgeTools.CsvEscape("-2.5") == "-2.5", "Localized numbers and safe spreadsheet export");
        var sorted = CsiBridgeTools.ApplyRowFilterAndSort([new() { ["X"]="1,5" },new(){["X"]="1,25"},new(){["X"]="2"}],null,"X",false);
        Check((string?)sorted[0]["X"]=="1,25" && (string?)sorted[2]["X"]=="2", "Comma decimal sort order");
        Check(StructuralTools.Attention(new(){["Type"]="Warning"}) &&
            StructuralTools.Attention(new(){["Message"]="unstable model"}) &&
            !StructuralTools.Attention(new(){["Type"]="Information",["Message"]="Total time"}), "Analysis messages");
        Check(StructuralTools.Coordinate(0)==0 && StructuralTools.Coordinate(3L)==3, "Plugin integer coordinates");
        var topology = JsonSerializer.SerializeToNode(StructuralTools.Topology(
            new(){["A"]=[-0.00001,0,0],["B"]=[1,0,0],["C"]=[0,0,0],["D"]=[0,0,1]},
            new(){["frame:1"]=["A","B"],["frame:2"]=["B","A"],["frame:3"]=["B","D"]},
            new(){["A"]=[true,true,true,false,false,false]},0.001,10))!;
        Check((int)topology["duplicate_count"]! == 1 && (int)topology["component_count"]! == 2 &&
            (int)topology["coincident_count"]! == 1 && (int)topology["isolated_count"]! == 1, "Topology fixtures");
        BatchChecks();
        StageChecks.Run();
        BridgeLoadChecks.Run();
        SapChecks.Run();
        Check(BridgeDemands.NeedsSteelSets("StICompStrength") && BridgeDemands.NeedsSteelSets("StUCompService") &&
            !BridgeDemands.NeedsSteelSets("PCCompFlexure"), "Steel demand sets must not be required for precast requests");
        var members = new[] { ("A", "B", "Combo", "1"), ("B", "A", "Combo", "1"),
            ("C", "D", "Combo", "1"), ("D", "Dead", "Staged Const", "1,25"), ("E", "Dead", "Static", "0") }
            .ToLookup(x => x.Item1, x => new Dictionary<string, object?>
                { ["CaseName"] = x.Item2, ["CaseType"] = x.Item3, ["ScaleFactor"] = x.Item4 });
        var issues = new HashSet<string>();
        Check(BridgeDemands.Expand("C", members, issues).Count == 1 && issues.Count == 0, "Nested staged combination");
        foreach (var bad in new[] { "A", "E", "missing" })
        {
            issues.Clear();
            Check(BridgeDemands.Expand(bad, members, issues).Count == 0 && issues.Count > 0, "Invalid combination " + bad);
        }
        Check(ToolBaker.IsGate("validate_bridge_design"), "Bridge validation must block dependent writes");
        foreach (var product in ProductConfig.All)
        {
            var fake = new Model();
            using var com = new CsiBridgeCom(product, fake);
            var docs = new CsiDocs("", product, root);
            var server = new McpServer(product.Key, "fixture");
            var safety = new TargetSafety(Path.Combine(root, product.Key));
            var baker = new ToolBaker(Path.Combine(root, product.Key, "recipes"));
            CsiBridgeTools.RegisterAll(server, com, docs);
            RvtStyleTools.RegisterAll(server, com, docs, safety, baker);
            async Task<string> Call(string name, string json, bool success)
            {
                var reply = JsonSerializer.SerializeToNode(await server.HandleToolsCallAsync(new()
                    { ["name"] = name, ["arguments"] = JsonNode.Parse(json) }))!;
                var text = (string)reply["content"]![0]!["text"]!;
                Check((bool)reply["isError"]! != success, name + " " + text);
                return text;
            }
            Check(Capabilities.Lookup(product.Namespace, "cFrameObj", "AddByCoord") == Access.Write &&
                Capabilities.Lookup(product.Namespace, "cFrameObj", "GetUnreviewed") == Access.Managed &&
                Capabilities.Lookup(product.Namespace, "cAnalyze", "RunAnalysis") == Access.Execute &&
                Capabilities.Lookup(product.Namespace, "cFrameObj", "Delete") == Access.Destructive, "Registry");
            var active = Path.GetFullPath(Path.Combine(root,"save-test"+product.FileExt));
            File.WriteAllText(active, "fixture");
            fake.Filename = active;
            await com.Sta.RunAsync(() => com.Checked("File.Save",new Dictionary<string,object?> { ["FileName"]=active }));
            Check(fake.Saved==(product.IsEtabs || product.IsBridge ? "" : active), "Wrong same-file save mode");
            var saveAsTarget = active + product.FileExt;
            await com.Sta.RunAsync(() => com.Checked("File.Save",new Dictionary<string,object?> { ["FileName"]=saveAsTarget }));
            Check(fake.Saved==saveAsTarget, "Save As target was lost");
            fake.Filename = product.IsEtabs ? null : "(Untitled)";
            Check((string?)JsonNode.Parse(await Call("status", "{}", true))!["model_file"] == "", "Untitled label treated as a path");
            await Call("snapshot_model_state", "{}", true);
            await Call("diff_model_state", "{}", true);
            await com.Sta.RunAsync(() => { com.ResetModelSession(); return true; });
            var stale = await Call("diff_model_state", "{}", false);
            Check(stale.Contains("MODEL_CHANGED"), "Reused stale same-path snapshot");
            var verify = """{"cases":["P"],"units":"kN_m_C","references":[{"case":"P","column":"FZ","expected":80,"tolerance":0.01}]}""";
            var report = JsonNode.Parse(await Call("verify_analysis", verify.Replace("80","80.005"), true))!;
            Check((double)report["comparisons"]![0]!["actual"]! == 80 &&
                (double)report["comparisons"]![0]!["absolute_error"]! > 0, "Missing comparison evidence");
            await Call("verify_analysis", verify.Replace("\"P\"", "\"p\""), true);
            await Call("verify_analysis",verify.Replace("80","80.1").Replace("0.01","0.01,\"relative_tolerance\":0.002"),true);
            Check(!fake.Selected, "Output selection leaked");
            var limited = new McpServer(product.Key, "limited", new() { AllowedToolNames = new(StringComparer.OrdinalIgnoreCase) { "status" } });
            RvtStyleTools.RegisterAll(limited, com, docs, safety, baker);
            Check(limited.Prompts.Count == 0, "Prompt depends on unavailable tools");
            Check(server.Prompts.Any(p => p.Name == "bridge_model_audit")==product.IsBridge, "Product prompt mismatch");
            int selections = fake.Selections;
            await Call("verify_analysis", verify.Replace("0.01", "-1"), false);
            await Call("verify_analysis", verify.Replace("0.01", "\"0.01\""), false);
            await Call("verify_analysis", verify.Replace("[\"P\"]", "[\"P\",\"p\"]"), false);
            await Call("verify_analysis", verify.Replace("[\"P\"]", "[\"Other\"]"), false);
            await Call("verify_analysis", """{"cases":["P"],"units":"N_m_C"}""", false);
            Check(selections == fake.Selections, "Invalid verification changed output selection");
            var mismatch = await Call("verify_analysis", verify.Replace("80", "90"), false);
            Check(!fake.Selected, "Failed verification leaked selection");
            Check(mismatch.Contains("measured") && mismatch.Contains("absolute error"), "Missing failed comparison values");
            await Call("verify_analysis", verify.Replace("kN_m_C", "N_m_C"), false);
            async Task PlanFile(string tool, string path, bool success) =>
                await Call("batch_execute", JsonSerializer.Serialize(new
                {
                    plan_only = true, steps = new[] { new { tool, args = new { path } } }
                }), success);
            var planned = Path.Combine(root, "planned");
            foreach (var tool in new[] { "open_model", "save_model" })
            {
                await PlanFile(tool, "relative" + product.FileExt, false);
                await PlanFile(tool, planned + ".txt", false);
                await PlanFile(tool, planned + product.FileExt.ToUpperInvariant(), true);
            }
            foreach (var ext in product.AllExtensions.Split(',', StringSplitOptions.TrimEntries).Skip(1))
                await PlanFile("open_model", planned + ext, true);
            await Call("run_analysis", "{}", false);
            if (product.IsBridge)
            {
                var cleanup = await Call("cleanup_bridge_design_job", """{"job_id":"invalid"}""", false);
                Check(cleanup.Contains("confirm_destructive"), "Cleanup requires explicit confirmation");
                var denied = await Call("run_bridge_design_batches", """{"name":"BOBJ1"}""", false);
                Check(denied.Contains("confirm_execution"), "Design must require explicit execution confirmation");
                var preview = JsonNode.Parse(await Call("batch_execute",
                    """{"plan_only":true,"steps":[{"tool":"run_bridge_design_batches","args":{"name":"BOBJ1"}}]}""", true))!;
                Check((int)preview["plan"]![0]!["risk"]! == 3, "Wrong batch design risk");
            }
            await Call("set_model_locked", """{"locked":false}""", false);
            await Call("open_model", """{"path":"x","confirm_destructive":true}""", false);
            await Call("set_units", """{"units":"kip_ft_F","expected_units":"kip_ft_F"}""", false);
            await Call("set_units", """{"units":"kip_ft_F","expected_revision":9}""", false);
            await Call("batch_execute", """{"steps":[{"tool":"set_units","args":{"units":"kip_ft_F"}},{"tool":"set_model_locked","args":{}}]}""", false);
            await Call("batch_execute", """{"plan_only":true,"steps":[{"tool":"run_analysis"}]}""", true);
            await Call("save_baked_tool", """{"name":"units","description":"fixture","parameters":["u"],"steps":[{"tool":"set_units","args":{"units":"{{u}}"}}]}""", true);
            await Call("run_baked_tool", """{"name":"units","params":{}}""", false);
            await Call("run_baked_tool", """{"name":"units","plan_only":true,"params":{"u":"kip_ft_F"}}""", true);
            fake.Locked = true;
            const string blocked = """{"steps":[{"tool":"preflight_check","continue_on_error":true},{"tool":"set_units","args":{"units":"kip_ft_F"}}]}""";
            var batch = JsonNode.Parse(await Call("batch_execute", blocked.Replace("\"steps\"", "\"stop_on_error\":false,\"steps\""), false))!;
            Check((int)batch["steps_skipped"]! == 1 && (bool)batch["results"]![0]!["result"]!["can_proceed"]! == false,
                "Blocked preflight must preserve its evidence and stop the batch");
            await Call("save_baked_tool", blocked.Replace("\"steps\"", "\"name\":\"gate\",\"description\":\"test\",\"steps\""), true);
            var recipe = JsonNode.Parse(await Call("run_baked_tool", """{"name":"gate"}""", false))!;
            Check((int)recipe["steps_skipped"]! == 1, "Saved workflow ignored preflight");
            await Call("run_baked_tool", """{"name":"gate","start_step":2}""", false);
            fake.Locked = false;
            await Call("batch_execute", """{"stop_on_error":false,"steps":[{"tool":"verify_analysis","args":{"cases":["absent"]}},{"tool":"set_units","args":{"units":"kip_ft_F"}}]}""", false);
            await Call("batch_execute", """{"steps":[{"tool":"set_units","args":{"units":"kip_ft_F"}},{"tool":"verify_analysis","args":{"references":[{}]}}]}""", false);
            var bulk = JsonNode.Parse(await Call("batch_execute", """{"stop_on_error":false,"steps":[{"tool":"list_tables"},{"tool":"status"}]}""", false))!;
            Check((int)bulk["steps_succeeded"]! == 1, "Independent read recovery");
            safety.UpdatePinFromStatus(new() { ["model_file"] = "", ["pid"] = 9 });
            Reject(() => safety.RequireWriteTarget("", 10));
            Reject(() => safety.RequireWriteTarget("moved", 9));
            await Call("set_units", """{"units":"kip_ft_F"}""", false);
            Check((bool)JsonNode.Parse(await Call("preflight_check", "{}", true))!["can_proceed"]! == false,
                "Preflight ignored a PID mismatch");
            safety.Pin.VerifiedForWrite = false;
            await Call("set_units", """{"units":"kip_ft_F"}""", false);
            safety.UpdatePinFromStatus(new() { ["model_file"] = "" });
            Check(fake.Writes == 0, "Preflight mutated the fixture");
            var command = """{"operation_id":"x","units":"kip_ft_F","expect_after":{"present_units":"kip_ft_F"}}""";
            await Call("set_units", command, true);
            await Call("set_units", command, true);
            await Call("set_units", """{"operation_id":"x","units":"kN_m_C"}""", false);
            Check(fake.Writes == 1 && fake.Units == 4, "Duplicate mutation");
            await Call("set_units", """{"units":"kN_m_C","expect_after":{"model_locked":true}}""", false);
            var records = safety.GetChangeRecords();
            Check(records.Count == 4 && records[0].Summary.EndsWith("unverified"), "Missing mutation audit");
            var source = Path.Combine(root, product.Key, "source" + product.FileExt);
            var other = Path.Combine(root, product.Key, "other" + product.FileExt);
            File.WriteAllText(source, "first");
            File.WriteAllText(other, "second");
            if (product.IsEtabs)
            {
                string sidecar = Path.ChangeExtension(source, ".$et");
                Check(CsiBridgeCom.ResolveEtabsPath(sidecar, source) == source &&
                    CsiBridgeCom.ResolveEtabsPath(source.ToUpperInvariant(), source) == source &&
                    CsiBridgeCom.ResolveEtabsPath(sidecar, other) == sidecar &&
                    CsiBridgeCom.ResolveEtabsPath(sidecar, null) == sidecar, "ETABS sidecar identity");
            }
            fake.Filename = source;
            safety.UpdatePinFromStatus(new() { ["model_file"] = source });
            const string solve = """{"cases":["p"],"confirm_execution":true}""";
            fake.IgnoreFlags = true;
            Check((await Call("run_analysis", solve, false)).Contains("VERIFICATION_FAILED") && fake.SolverCalls == 0,
                "Unverified run flags reached the solver");
            fake.IgnoreFlags = false;
            var solved = JsonNode.Parse(await Call("run_analysis", solve, true))!;
            Check(fake.SolverCalls == 1 && (string)solved["selected_cases"]![0]! == "P" &&
                (bool)solved["provenance"]!["changed_since_analysis"]! == false, "Case selection and provenance");
            var cp = safety.CopyCheckpoint(source, "first");
            safety.CopyCheckpoint(other, "second");
            Check(safety.ListCheckpoints(source).Single().Id == cp.Id && !safety.DeleteCheckpoint(cp.Id, other),
                "Cross-model checkpoint isolation");
            var ledger = Path.Combine(root, product.Key, "changes.jsonl");
            File.WriteAllText(ledger, File.ReadAllText(ledger).Replace("arguments_sha256", "altered"));
            Check((bool)safety.VerifyLedgerIntegrity()["valid"]! == false, "Unaudited change details");
            var ro = new McpServer("restricted", "1", new() { ReadOnlyMode = true });
            var policy = new Engineering(ro, com, safety);
            server.TryGetTool("connect", out var connect);
            Reject(() => policy.Authorize(connect, new() { ["mode"] = "start" }));
            var sample = JsonNode.Parse("""{"product":"x","protocolVersion":"1.0","op":"invoke","token":"bad"}""")!.AsObject();
            sample["product"] = product.Key;
            sample["requestId"] = Guid.NewGuid().ToString("N");
            var session = new PipeSession(product.Key, "valid");
            Check(!session.Accept(sample), "Bad token");
            sample["token"] = "valid";
            Check(session.Accept(sample) && !session.Accept(sample), "Replay");
            Console.WriteLine(product.Key + " policy, workflow, read-back, replay and ledger checks passed.");
        }

        using var input = new MemoryStream(Encoding.UTF8.GetBytes("橋\r\n{}\n1234567\n"));
        var reader = new PipeFrames(input);
        Check(await reader.ReadAsync(5, default) == "橋" && await reader.ReadAsync(2, default) == "{}", "Framing");
        try { await reader.ReadAsync(5, default); throw new Exception("Oversize frame"); }
        catch (InvalidDataException) { }
        Reject(() => CsiBridgeCom.RowsFromFlat(["a", "b"], [1], 1));
        Reject(() => CsiBridgeCom.RowsFromColumns(new() { ["n"] = 1, ["FX"] = new List<object?> { double.NaN } }, "n"));
        Reject(() => Verification.RunFlags(new() { ["NumberItems"] = 2, ["CaseName"] = new List<object?> { "P" },
            ["Run"] = new List<object?> { true } }));
        Reject(() => Verification.RunFlags(new() { ["NumberItems"] = 1, ["CaseName"] = new List<object?> { "P" },
            ["Run"] = new List<object?> { "true" } }));
        Reject(() => Verification.RequireFinished(new() { ["A"] = 4 }, ["A", "B"]));
        Reject(() => Verification.Cases(new() { ["CaseName"] = new List<object?> { "A" } }));
        Reject(() => Verification.Cases(new() { ["CaseName"] = new List<object?> { "A" },
            ["NumberItems"] = 1, ["Status"] = new List<object?> { 3.9 } }));
        var reaction = new Dictionary<string, object?> { ["LoadCase"] = "P", ["FZ"] = 80d, ["ParamMy"] = -30d };
        var reference = JsonNode.Parse("""[{"case":"P","column":"MY","expected":-30,"tolerance":0}]""")!.AsArray();
        Check(Verification.CheckReactions([reaction], ["P"], reference).Count == 1, "Moment alias");
        Reject(() => Verification.CheckReactions([reaction, reaction], ["P"], reference));
        Reject(() => Verification.CheckReactions([reaction], ["P","Q"], null));
        Reject(() => Verification.CheckReactions([reaction, new() { ["LoadCase"] = "Q", ["FZ"] = 1 }], ["P"], null));
        foreach (object invalid in new object[] { "-30", double.NaN, double.PositiveInfinity, false })
        {
            reaction["ParamMy"] = invalid;
            Reject(() => Verification.CheckReactions([reaction], ["P"], reference));
        }
        Reject(() => Verification.Compare(10, 12, 1));
        Reject(() => Verification.Compare(10, 10, double.NaN));
        // Independent textbook support reactions (kN), equilibrium about left bearing (kN m).
        foreach (var (span, x, load, left, right) in new[] { (20d, 10d, 80d, 40d, 40d), (30d, 6d, 50d, 40d, 10d) })
        {
            Verification.Compare(left + right, load, 1e-9);
            Verification.Compare(right * span, load * x, 1e-9);
        }
        var rows = Enumerable.Range(0, 10000).Select(i => new Dictionary<string, object?> { ["i"] = i }).ToList();
        Check((int)CsiBridgeTools.Page(rows, 0, 100)["next_cursor"]! == 100 &&
            CsiBridgeTools.Page(rows, 9900, 100)["next_cursor"] == null, "Page boundary");
        Reject(() => CsiBridgeTools.Page(rows, 0, 0));
        var rpc = new McpServer("bench", "1");
        foreach (var size in new[] { 100, 1000, 10000 })
        {
            var samples = new List<double>();
            var allocated = GC.GetTotalAllocatedBytes();
            for (int i = 0; i < 101; i++)
            {
                var timer = Stopwatch.StartNew();
                await rpc.HandleLineAsync("""{"jsonrpc":"2.0","id":1,"method":"ping"}""");
                JsonSerializer.SerializeToUtf8Bytes(CsiBridgeTools.Page(rows, 0, size));
                if (i > 0) samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            Console.WriteLine($"Offline ping + {size} row JSON p50/p95/p99 ms {samples[49]:F3}/{samples[94]:F3}/{samples[98]:F3}, allocated {GC.GetTotalAllocatedBytes()-allocated} bytes");
        }
    }
}
