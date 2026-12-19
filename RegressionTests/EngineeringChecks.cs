using CSiBridge.Mcp;
using Csix.Transport;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class EngineeringChecks
{
    // No vendor helper, process, model file or license. Exercise the same reflection and STA path.
    private interface IAnalysis
    {
        int GetCaseStatus(ref int NumberItems, ref string[] CaseName, ref int[] Status);
    }

    private interface ISelection
    {
        int DeselectAllCasesAndCombosForOutput();
        int SetCaseSelectedForOutput(string Name);
    }

    private interface IResults
    {
        ISelection Setup { get; }
        int BaseReact(ref int NumberResults, ref string[] LoadCase, ref double[] FZ);
    }

    private sealed class Model : IAnalysis, ISelection, IResults
    {
        public IAnalysis Analyze => this;
        public IResults Results => this;
        public ISelection Setup => this;
        public int DeselectAllCasesAndCombosForOutput() => 0;
        public int SetCaseSelectedForOutput(string Name) => Name == "P" ? 0 : 1;
        public int BaseReact(ref int NumberResults, ref string[] LoadCase, ref double[] FZ)
        {
            NumberResults = 1;
            LoadCase = ["P"];
            FZ = [80];
            return 0;
        }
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
        public bool GetModelIsLocked() => false;
        public string GetModelFilename() => "";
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
            var verify = """{"cases":["P"],"units":"kN_m_C","references":[{"case":"P","column":"FZ","expected":80,"tolerance":0.01}]}""";
            await Call("verify_analysis", verify, true);
            await Call("verify_analysis", verify.Replace("80", "90"), false);
            await Call("verify_analysis", verify.Replace("kN_m_C", "N_m_C"), false);
            await Call("run_analysis", "{}", false);
            await Call("set_model_locked", """{"locked":false}""", false);
            await Call("open_model", """{"path":"x","confirm_destructive":true}""", false);
            await Call("set_units", """{"units":"kip_ft_F","expected_units":"kip_ft_F"}""", false);
            await Call("set_units", """{"units":"kip_ft_F","expected_revision":9}""", false);
            await Call("batch_execute", """{"steps":[{"tool":"set_units","args":{"units":"kip_ft_F"}},{"tool":"set_model_locked","args":{}}]}""", false);
            await Call("batch_execute", """{"plan_only":true,"steps":[{"tool":"run_analysis"}]}""", true);
            await Call("save_baked_tool", """{"name":"units","description":"fixture","parameters":["u"],"steps":[{"tool":"set_units","args":{"units":"{{u}}"}}]}""", true);
            await Call("run_baked_tool", """{"name":"units","params":{}}""", false);
            await Call("run_baked_tool", """{"name":"units","plan_only":true,"params":{"u":"kip_ft_F"}}""", true);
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
        Reject(() => Verification.RequireFinished(new() { ["A"] = 4 }, ["A", "B"]));
        Reject(() => Verification.Cases(new() { ["CaseName"] = new List<object?> { "A" } }));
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
