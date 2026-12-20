using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using System.Diagnostics;

internal static class LiveModel
{
    internal static bool IsBridgeSuite(string suite) => suite is "--job-status" or "--loads-pc" or "--loads-box" or "--loads-tee" or "--stage-i" or "--stage-u" or "--stage-pc" or "--stage-missing" or "--batch-gateway" or "--batch-restart" or "--batch-interrupt" or "--batch-box" or "--batch-tee" or "--batch-precast" or "--bridge" or "--plugin" or "--design" or
        "--design-full" or "--design-slab" or "--design-steel" or "--design-u" or "--design-precast" or
        "--design-tee" or "--design-flexure" or "--design-shear" or "--audit-steel" or "--sample-box" or "--sample-tee" or "--sample-precast";

    public static async Task Run(ProductConfig product, string suite)
    {
        if (!product.IsBridge && IsBridgeSuite(suite))
            throw new ArgumentException("This test requires CSiBridge");
        if (!product.IsSap2000 && suite is "--sap-members" or "--sap-results")
            throw new ArgumentException("This test requires SAP2000");
        if (suite=="--stories" && !product.IsEtabs) throw new ArgumentException("Requires ETABS");
        bool batches = suite.StartsWith("--batch-");
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "csix.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--product", product.Key, "--no-toast", "--tool-timeout-sec", suite == "--batch-gateway" ? "60" : batches ? "1800" : "120" }
        };
        var hostPath = Path.GetFullPath("PluginTests/bin/Release/net8.0-windows/PluginTests.exe");
        if (suite == "--plugin" && !File.Exists(hostPath))
            throw new FileNotFoundException("Build PluginTests in Release and run from the repository root.", hostPath);
        using var initialServer = Process.Start(start) ?? throw new Exception("Gateway launch failed");
        var server = initialServer;
        using var plugin = suite == "--plugin" ? Process.Start(new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, ArgumentList = { com.InstallDir }
        }) ?? throw new Exception("Plugin test host launch failed") : null;
        bool connected = false;
        var temp = Directory.CreateTempSubdirectory("csix-live-");
        string path = Path.Combine(temp.FullName, "test" + product.FileExt);
        Console.WriteLine($"{product.Key} test file {path}");
        int id = 0;
        async Task<JsonNode> Call(string name, object? input = null)
        {
            Console.WriteLine($"Starting {name}");
            var arguments = JsonSerializer.SerializeToNode(input ?? new {})!.AsObject();
            if (name is "run_analysis" or "run_bridge_design_batches" or "start_bridge_design_job" or "resume_bridge_design_job" or "cancel_bridge_design_job") arguments["confirm_execution"] = true;
            if (name is "new_blank_model" or "new_bridge_model" or "open_model" ||
                name == "disconnect" && (bool?)arguments["close_app"] == true)
            {
                var active = (string?)(await Call("status"))["model_file"];
                if (!string.IsNullOrWhiteSpace(active) && !string.Equals(active, path, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Unexpected live fixture target");
                arguments["confirm_model"] = string.IsNullOrWhiteSpace(active) ? "UNSAVED" : active;
                arguments["confirm_destructive"] = true;
            }
            if (name == "set_model_locked") arguments["confirm_destructive"] = true;
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method = "tools/call",
                @params = new { name, arguments } });
            await server.StandardInput.WriteLineAsync(line);
            var reply = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(batches ? 1820 : 140))
                ?? throw new Exception("Gateway exited");
            var response = JsonNode.Parse(reply) ?? throw new Exception("Empty gateway response");
            if ((int)response["id"]! != id) throw new Exception("Wrong response ID");
            var result = response["result"] ?? throw new Exception(response.ToJsonString());
            var data = JsonNode.Parse((string)result["content"]![0]!["text"]!)!;
            if (name is "connect" or "run_analysis" or "get_results" or "disconnect" or "modal_summary" or "bridge_design_codes")
                Console.WriteLine($"{name} {data.ToJsonString()}");
            if ((bool)result["isError"]!) throw new Exception(data.ToJsonString());
            if (name == "connect") connected = true;
            if (name == "disconnect") connected = false;
            return data;
        }
        async Task<JsonNode> Api(string method, params object?[] args)
        {
            Console.WriteLine(method);
            var data = await Call("call_api", new { path = method, args });
            if (!(bool)data["ok"]!) throw new Exception(method + " failed: " + data);
            return data["outputs"]!;
        }

        try
        {
            JsonNode status;
            if (plugin != null)
            {
                if (await plugin.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2)) != "PLUGIN_READY")
                    throw new Exception("Plugin host did not start");
                status = await Call("connect", new { mode = "attach", pid = plugin.Id });
                if ((string?)status["transport"] != "in-process-pipe" || (int?)status["pid"] != plugin.Id)
                    throw new Exception("Not connected to test plugin");
            }
            else
            {
                status = await Call("connect", new { mode = "start", visible = false,
                    program_path = Path.Combine(com.InstallDir, product.ProcessName + ".exe") });
                if (status["started_here"]?.GetValue<bool>() != true)
                    throw new Exception("Expected a newly launched application.");
            }
            if ((string?)status["present_units"] != "kN_m_C") throw new Exception("Wrong startup units");
            if (suite=="--job-status")
            {
                string jobId=Environment.GetEnvironmentVariable("CSIX_TEST_JOB") ?? throw new ArgumentException("Set CSIX_TEST_JOB");
                var job=BridgeJob.Get(jobId);
                if ((bool?)job["active"]!=false || (bool?)job["coverage_verified"]!=true || job["cleaned_utc"]!=null)
                    throw new InvalidDataException("Use an inactive complete retained job");
                var root=(string)job["directory"]!;
                string model=Path.Combine(root,"batch-1","design.bdb");
                BridgeJob.Plain(Path.GetDirectoryName(model)!);
                var files=BridgeEvidence.Inventory(model);
                if (BridgeEvidence.Hash(model)!=(string?)job["batches"]![0]!["verification"]!["output_sha256"])
                    throw new InvalidDataException("Changed BDB");
                BridgeEvidence.Copy(model,path,files);
                await Call("open_model",new {path});
                var bridge=(string)job["evidence"]!["identity"]!["Bridge"]!;
                foreach(string tool in new[]{"get_bridge_design_status","get_bridge_design_diagnostics"})
                {
                    var result=await Call(tool,new {name=bridge});
                    var requests=result["request_summary"]!.AsArray();
                    Console.WriteLine(requests);
                    if (requests.Count!=3 || requests.Any(r=>(string?)r!["result_state"]!="results_available" ||
                        (int?)r["visible_station_rows"]!=8 || tool.EndsWith("diagnostics") && (int?)r["demand_count"] is not >0))
                        throw new Exception("Unexpected request summary");
                }
                BridgeEvidence.Verify(model,files);
                return;
            }
            if (product.IsEtabs && suite is "--advanced" or "--stories")
            {
                await Call("new_blank_model", new { grid = new { NumberStorys = suite=="--stories"?2:1, TypicalStoryHeight = 3d,
                    BottomStoryHeight = 3d, NumberLinesX = 2, NumberLinesY = 2, SpacingX = 5d, SpacingY = 5d } });
                await Api("PropMaterial.SetMassSource", 1, 0);
            }
            else await Call("new_blank_model");
            var blank = await Call("status");
            if ((string?)blank["present_units"] != "kN_m_C") throw new Exception("Wrong model units");
            if (IsBridgeSuite(suite) && suite != "--plugin")
            {
                bool sample = suite is "--sample-box" or "--sample-tee" or "--sample-precast";
                bool segmented = suite is not ("--bridge" or "--design" or "--audit-steel");
                int secType = suite switch { "--loads-pc"=>11, "--loads-tee"=>7, "--stage-i" or "--stage-missing" => 9, "--stage-u" => 14, "--stage-pc" => 11, "--design-slab" => 8, "--design-steel" or "--audit-steel" => 9, "--design-u" => 14, "--design-precast" or "--sample-precast" or "--batch-precast" => 11, "--design-tee" or "--sample-tee" or "--batch-tee" => 7, _ => 2 };
                double spanLen = suite == "--design-slab" ? 12d : 24d;
                await Call("new_bridge_model", new { span_lengths = new[] { spanLen }, section_type = secType });
                var summary = await Call("bridge_summary");
                var name = (string)summary["bridge_objects"]![0]!["name"]!;
                // Use two segments on the box/steel and one on the short slab to bound the design run.
                if (segmented)
                    await Call("update_bridge_object", new { name, same_parameters = false, max_deck_segment_length = 12d });
                else
                    await Call("update_bridge_object", new { name, same_parameters = false });
                // Composite steel I-girders require nonlinear staged-construction load cases (generate_nllc=true)
                // to populate non-composite Mdnc demands before Strength/Service superstructure design.
                var generated = await Call("generate_default_bridge_loads", new { name,
                    generate_nllc = suite is not ("--audit-steel" or "--stage-missing") && secType is 9 or 11 or 14 });
                if (suite.StartsWith("--loads-"))
                {
                    var moving = await Call("audit_moving_loads");
                    Console.WriteLine(moving);
                    var stress = await Call("audit_prestress");
                    Console.WriteLine(stress);
                    if ((bool?)moving["checks_passed"]!=true || moving["assigned_lanes"]!.AsArray().Count!=2 ||
                        moving["assignment_sample"]![0]!["vehicles"]!.AsArray().Count==0)
                        throw new Exception("Moving load audit failed");
                    if (secType==11 && ((int?)stress["tendons"]!=16 || (int?)stress["load_assignments"]!=16 ||
                        (bool?)stress["checks_passed"]!=true)) throw new Exception("Precast tendon audit failed");
                    if (secType!=11 && ((int?)stress["tendons"]!=0 || (string?)stress["status"]!="incomplete"))
                        throw new Exception("Missing tendon evidence passed");
                    return;
                }
                if (suite.StartsWith("--stage-"))
                {
                    var report = await Call("validate_staged_construction", new { name });
                    Console.WriteLine(report);
                    if (suite == "--stage-missing")
                    {
                        if ((bool?)report["checks_passed"] != false || !report["issues"]!.ToJsonString().Contains("Mdnc") ||
                            !report["issues"]!.ToJsonString().Contains("Mdc") || (int?)report["stages"] != 0 ||
                            (int?)report["operations"] != 0)
                            throw new Exception("Missing steel dependency was not flagged");
                    }
                    else if ((int?)report["stages"] != (secType==11 ? 4 : 5) ||
                        (int?)report["operations"] != (secType switch { 9=>17, 14=>15, _=>12 }) ||
                        (secType!=11 && (report["steel_dependencies"]?["Mdnc"]?.AsArray().Count != 2 ||
                                         report["steel_dependencies"]?["Mdc"]?.AsArray().Count != 2)) ||
                        (bool?)report["checks_passed"] != true)
                        throw new Exception("Staging audit failed");
                    return;
                }
                if (suite == "--audit-steel")
                {
                    Console.WriteLine(generated);
                    var blocked = await Call("audit_bridge_demands", new { name });
                    Console.WriteLine(blocked);
                    if (!generated.ToJsonString().Contains("generate_nllc") || (bool?)blocked["can_proceed"] != false ||
                        !blocked["issues"]!.ToJsonString().Contains("Mdnc"))
                        throw new Exception("Expected missing Mdnc warning and failed demand audit");
                    return;
                }
                var codes = await Call("bridge_design_codes");
                if (suite is "--design" or "--design-flexure" or "--design-shear")
                {
                    await Call("save_model", new { path });
                    var keep = suite switch { "--design-flexure" => "Flexure", "--design-shear" => "Shear", _ => "Service" };
                    foreach (var request in codes["design_requests"]!.AsArray())
                    {
                        var label = (string)request!;
                        if (label.Contains(keep, StringComparison.OrdinalIgnoreCase)) continue;
                        var removed = await Call("call_api", new { path = "BridgeDesign.Request.Delete",
                            args = new[] { label }, confirm_destructive = true });
                        if (!(bool)removed["ok"]!) throw new Exception("Could not isolate " + keep + " request");
                    }
                }
                await Call("save_model", new { path });
                if (codes["design_requests"]!.AsArray().Count == 0) throw new Exception("No design requests");
                if (sample)
                {
                    // Scope only freshly generated test models, never the regular design suites.
                    Console.WriteLine("PARTIAL design sample: DSet-1, midspan only (11.9..12.1 m).");
                    var generatedRequests = await Api("BridgeDesign.GetRequestsSuper", name);
                    var labels = generatedRequests["RequestName"]!.AsArray().Select(x => (string)x!).ToArray();
                    if (labels.Length != 3 || !new[] {"Flexure","Shear","Stress"}.All(k => labels.Any(n => n.Contains(k))))
                        throw new Exception("Unexpected concrete fixture requests");
                    const string method = "BridgeDesign.Request.Superstructure.";
                    foreach (var label in labels)
                    {
                        var sets = await Api(method + "GetDemandNameList", label);
                        var demands = sets["DemandName"]!.AsArray().Select(x => (string)x!).ToArray();
                        if (demands.Length != (int)sets["NumberDemandNames"]! || !demands.Contains("DSet-1"))
                            throw new Exception("Unexpected demand sets");
                        foreach (var other in demands.Where(d => d != "DSet-1"))
                        {
                            var result = await Call("call_api", new { path = method + "DeleteDemand",
                                args = new[] { label, other }, confirm_destructive = true });
                            if ((bool?)result["ok"] != true) throw new Exception(result.ToJsonString());
                        }
                        await Api(method + "SetStationRanges", label, 1, new[] { 1 }, new[] { true }, new[] { true },
                            new[] { 11.9 }, new[] { 12.1 });
                        var range = await Api(method + "GetStationRanges", label);
                        var remaining = await Api(method + "GetDemandNameList", label);
                        if ((int)remaining["NumberDemandNames"]! != 1 || (string?)remaining["DemandName"]?[0] != "DSet-1" ||
                            (int)range["NumberStationRanges"]! != 1 || (bool?)range["UseStationStart"]?[0] != true ||
                            (bool?)range["UseStationEnd"]?[0] != true || (double?)range["StationStart"]?[0] != 11.9 ||
                            (double?)range["StationEnd"]?[0] != 12.1)
                            throw new Exception("Sample scope read-back failed");
                    }
                    await Call("save_model", new { path });
                }
                var before = await Api("BridgeDesign.GetRequestsSuper", name);
                Console.WriteLine(before);
                if ((int)before["NumberRequests"]! < 1) throw new Exception("No superstructure request");
                if (segmented &&
                    !before["RequestName"]!.AsArray().Any(x => ((string)x!).StartsWith("Strength", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Missing strength request");
                if (suite is "--design-steel" or "--design-u" && !before["RequestName"]!.AsArray().Any(x => ((string)x!).StartsWith("Service")))
                    throw new Exception("Missing service request");
                var analysis = await Call("run_analysis");
                if ((string?)analysis["cases"]?["MOVE1"] != "finished" || (int)analysis["failed"]! != 0)
                    throw new Exception("Bridge analysis failed");
                var combinations = await Call("check_load_combinations");
                Console.WriteLine("COMBOS " + combinations.ToJsonString());
                if ((int?)combinations["combinations"]?["members"] is not > 0)
                    throw new Exception("No combination members");
                // Unused defaults (e.g. FatIGroup1) can be empty. Gate on the selected requests below.
                var audit = await Call("audit_bridge_demands", new { name });
                var ready = await Call("validate_bridge_design", new { name });
                Console.WriteLine(ready);
                if (secType is 9 or 11 or 14 && ready["composite_candidates"]!.AsArray().Count == 0)
                    throw new Exception("Missing section for staged fixture");
                if ((bool?)audit["can_proceed"] != true || (bool?)ready["can_proceed"] != true)
                    throw new Exception("Bridge demand verification failed");
                var cuts = await Call("get_bridge_super_cut_results", new { bridge_name = name, kind = "locations" });
                Console.WriteLine($"Bridge cuts: {cuts["cut_count"]}");
                if ((int)cuts["cut_count"]! == 0) throw new Exception("Missing bridge cuts");
                var forces = await Call("get_bridge_super_cut_results", new { bridge_name = name, kind = "forces",
                    cases = new[] { "MOVE1" }, cut_index = Math.Max(1, (int)cuts["cut_count"]! / 2) });
                Console.WriteLine(forces);
                if ((int)forces["count"]! < 2 || !forces["rows"]!.AsArray().Any(row =>
                    (string?)row!["LoadCase"] == "MOVE1" && Math.Abs((double)row["M3"]!) > 0))
                    throw new Exception("Missing moving load envelope");
                if (suite == "--design-steel" && Environment.GetEnvironmentVariable("CSIX_EXPECTED_M3") is string reference &&
                    !forces["rows"]!.AsArray().Any(row => Math.Abs((double)row!["M3"]! -
                        double.Parse(reference, System.Globalization.CultureInfo.InvariantCulture)) < 0.1))
                    throw new Exception("MOVE1 M3 regression");
                if (suite == "--bridge") return;
                await Call("save_model", new { path });
                if (batches)
                {
                    var bytes = File.ReadAllBytes(path);
                    if (suite == "--batch-gateway")
                    {
                        try { await Call("run_bridge_design_batches", new { name }); }
                        catch (Exception ex) when (ex.Message.Contains("OPERATION_TIMEOUT"))
                        {
                            var hint = (string)JsonNode.Parse(ex.Message)!["recovery_hint"]!;
                            var jobId = hint.Split(' ')[1].TrimEnd(',');
                            Console.WriteLine(hint);
                            var wait = Stopwatch.StartNew();
                            while (wait.Elapsed.TotalSeconds < 90)
                            {
                                var state = await Call("get_bridge_design_job", new { job_id = jobId });
                                if ((bool?)state["active"] == false)
                                {
                                    string root = (string)state["directory"]!;
                                    if (!File.Exists(Path.Combine(root, "gateway-timeout.txt")) ||
                                        File.ReadLines(Path.Combine(root, "progress.log")).Count(l => l.Contains("Warning:")) != 1 ||
                                        (bool?)state["coverage_verified"] != false ||
                                        (string?)state["state"] is not ("cancelled" or "timeout_unknown") ||
                                        !bytes.SequenceEqual(File.ReadAllBytes(path)))
                                        throw new Exception("Bad gateway timeout evidence: " + state);
                                    return;
                                }
                                await Task.Delay(1000);
                            }
                            throw new TimeoutException("Worker still active: " + jobId);
                        }
                        throw new Exception("Expected gateway deadline");
                    }
                    if (suite == "--batch-interrupt")
                    {
                        try { await Call("run_bridge_design_batches", new { name, batch_timeout_sec = 1 }); }
                        catch (Exception ex) when (ex.Message.Contains("OPERATION_TIMEOUT"))
                        {
                            var hint = (string)JsonNode.Parse(ex.Message)!["recovery_hint"]!;
                            var interruptedId = hint.Split(' ')[1].TrimEnd(',');
                            var interrupted = await Call("get_bridge_design_job", new { job_id = interruptedId });
                            if ((bool?)interrupted["coverage_verified"] != false || (string?)interrupted["state"] != "failed" ||
                                (bool?)interrupted["active"] != false || interrupted["batches"]![0]!["exit_code"] == null ||
                                !bytes.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Bad native timeout evidence");
                            await Call("status");
                            Console.WriteLine(hint);
                            return;
                        }
                        throw new Exception("Expected native timeout");
                    }
                    if (suite == "--batch-restart")
                    {
                        async Task<JsonNode> Poll(string jobId, bool interrupt)
                        {
                            using var observer = Process.Start(start)!;
                            try
                            {
                                var timer = Stopwatch.StartNew();
                                while (timer.Elapsed.TotalMinutes < 30)
                                {
                                    await Task.Delay(1500);
                                    await observer.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
                                    {
                                        jsonrpc = "2.0", id = ++id, method = "tools/call",
                                        @params = new { name = "get_bridge_design_job", arguments = new { job_id = jobId } }
                                    }));
                                    var response = JsonNode.Parse((await observer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)))!)!;
                                    var status = JsonNode.Parse((string)response["result"]!["content"]![0]!["text"]!)!;
                                    if ((string?)status["job_id"] != jobId) throw new Exception(status.ToJsonString());
                                    if ((bool?)status["active"] == false) return status;
                                    if (interrupt && (int?)status["last_verified_batch"] == 1 && (string?)status["state"] == "running")
                                    {
                                        await Call("cancel_bridge_design_job", new { job_id = jobId });
                                        interrupt = false;
                                    }
                                }
                                throw new TimeoutException(jobId);
                            }
                            finally { observer.StandardInput.Close(); await observer.WaitForExitAsync(); }
                        }
                        string original = (string)(await Call("start_bridge_design_job", new { name }))["job_id"]!;
                        Console.WriteLine("Original " + original);
                        var stopped = await Poll(original, true);
                        if ((string?)stopped["state"] != "cancelled" || (int?)stopped["last_verified_batch"] != 1)
                            throw new Exception("Bad cancellation " + stopped["state"]);
                        await Call("disconnect", new { close_app = true, preserve_job_id = original });
                        if (!bytes.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Closing changed the source BDB");
                        server.StandardInput.Close();
                        await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                        server = Process.Start(start) ?? throw new Exception("Gateway restart failed");
                        Console.WriteLine($"Gateway restarted {initialServer.Id} -> {server.Id}");
                        var fresh = await Call("connect", new { mode = "start", visible = false,
                            program_path = Path.Combine(com.InstallDir, product.ProcessName + ".exe") });
                        if ((bool?)fresh["started_here"] != true) throw new Exception("Expected fresh test instance");
                        await Call("open_model", new { path });
                        string resumed = (string)(await Call("resume_bridge_design_job", new { name, job_id = original }))["job_id"]!;
                        Console.WriteLine("Replacement " + resumed);
                        var completed = await Poll(resumed, false);
                        if ((string?)completed["batches"]?[0]?["verification"]?["reused_from"] != original ||
                            (bool?)completed["coverage_verified"] != true || (int?)completed["last_verified_batch"] != 5 ||
                            !bytes.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Invalid restart evidence");
                        return;
                    }
                    var report = await Call("run_bridge_design_batches", new { name });
                    var job = await Call("get_bridge_design_job", new { job_id = (string)report["job_id"]! });
                    if ((bool?)job["coverage_verified"] != true || (bool?)job["active"] != false ||
                        (int?)job["last_verified_batch"] != report["batches"]!.AsArray().Count)
                        throw new Exception("Missing completed job manifest");
                    Console.WriteLine(report);
                    if ((int?)report["schema_version"] != 2) throw new Exception("Missing batch evidence schema");
                    var savedSummary = JsonNode.Parse(File.ReadAllBytes((string)report["evidence"]!["summary_file"]!))!;
                    foreach (var item in report["batches"]!.AsArray())
                    {
                        var folder = Path.GetDirectoryName((string)item!["model"]!)!;
                        var export = JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, "results.json")))!;
                        if ((int?)export["schema_version"] != 2 || export["tables"]?["status"]?.AsArray().Count != 24 ||
                            !JsonNode.DeepEquals(export["evidence"]?["source"], savedSummary["evidence"]) ||
                            export["evidence"]?["source"]?["identity"]?["Units"] == null)
                            throw new Exception("Invalid exported evidence in " + folder);
                    }
                    if ((bool?)report["coverage_verified"] != true || (int?)report["station_sides"] != 8 ||
                        (int?)report["unique_assignments"] != (secType == 11 ? 104 : 14) ||
                        report["batches"]!.AsArray().Count != (secType == 11 ? 6 : 5) ||
                        !bytes.SequenceEqual(File.ReadAllBytes(path)))
                        throw new Exception("Incomplete batch coverage or changed source file");
                    return;
                }
                await Call("disconnect", new { close_app = true });
                using var design = Process.Start(new ProcessStartInfo(Path.Combine(com.InstallDir, "CSiBridge.exe"))
                {
                    UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                    ArgumentList = { path, "/B", "P", "/C" }
                })!;
                Console.WriteLine($"Design process {design.Id}");
                try { await WaitForDesign(design, before["RequestName"]!.ToJsonString(), suite == "--design-full" ? 1800 : 300); }
                catch (TimeoutException)
                {
                    foreach (var log in temp.GetFiles("*.LOG"))
                    {
                        Console.Error.WriteLine($"Last CSI log writes: {log.Name} {log.LastWriteTimeUtc:O}, {log.Length} bytes");
                        foreach (var line in File.ReadLines(log.FullName).TakeLast(8)) Console.Error.WriteLine(line);
                    }
                    throw;
                }
                Console.WriteLine($"Design process exited {design.ExitCode}");
                if (design.ExitCode != 0) throw new Exception("CSiBridge design failed");
                await Call("connect", new { mode = "start", visible = false,
                    program_path = Path.Combine(com.InstallDir, "CSiBridge.exe") });
                await Call("open_model", new { path });
                var designSummary = await Call("get_design_summary");
                if (designSummary["tables"]!.AsArray().Count == 0) throw new Exception("Missing design summary");
                var after = await Api("BridgeDesign.GetRequestsSuper", name);
                Console.WriteLine(after);
                // The batch process can exit successfully even when individual
                // requests fail. Require a status for every original request.
                var names = before["RequestName"]!.AsArray();
                var statuses = after["RequestStatus"]!.AsArray();
                if (names.Count != (int)before["NumberRequests"]! ||
                    !JsonNode.DeepEquals(names, after["RequestName"]) || statuses.Count != names.Count ||
                    statuses.Any(code => (int)code! != 4))
                    throw new Exception($"Incomplete bridge design. Requests {names.ToJsonString()}, statuses {statuses.ToJsonString()}");
                var tables = await Call("list_tables", new { contains = "Bridge Super Design" });
                var keys = tables["tables"]!.AsArray().Select(row => (string)row!["TableKey"]!).ToArray();
                if (suite is "--design-steel" or "--design-u")
                {
                    string[] families = ["Design Result Status", "SteelICompStrgth-Prop", "SteelICompStrgth-FlxPs",
                        "SteelICompStrgth-FlxNg", "SteelICompStrgth-Shear", "SteelICompStrgth-FractrPos",
                        "SteelICompStrgth-FractrNeg", "SteelICompStrgth-ShrCnectr", "SteelICompServ-Prop",
                        "SteelICompServ-FlxPs", "SteelICompServ-FlxNg"];
                    if (suite == "--design-u")
                        families = families.Where(f => !f.Contains("Fractr")).Select(f => f.Replace("SteelI", "SteelU")).ToArray();
                    foreach (var family in families)
                        if (!keys.Any(k => k.EndsWith(family, StringComparison.Ordinal)))
                            throw new Exception("Missing " + family);
                }
                var sampledRequests = new HashSet<string>();
                foreach (var key in keys)
                {
                    var table = await Call("get_table", new { table_key = key, max_rows = 2,
                        csv_path = Path.Combine(temp.FullName, $"table-{id}.csv") });
                    Console.WriteLine($"{key}: {table["count"]} rows, first row {table["rows"]?[0]}");
                    if (sample && !key.EndsWith("Design Result Status", StringComparison.Ordinal))
                    {
                        foreach (var result in table["rows"]!.AsArray())
                        {
                            if (!CsiBridgeTools.TryNumber(result!["Station"]!.ToString(), out var station) ||
                                Math.Abs(station - 12) > 1e-6) throw new Exception("Unexpected sample station");
                            sampledRequests.Add((string)result["DesReqName"]!);
                        }
                    }
                    if (suite == "--design-steel" && key.EndsWith("SteelICompStrgth-FlxPs") &&
                        Environment.GetEnvironmentVariable("CSIX_EXPECTED_MRPOS") is string expected)
                    {
                        var culture = System.Globalization.CultureInfo.InvariantCulture;
                        double actual = double.Parse(((string)table["rows"]![0]!["MrPos"]!).Replace(',', '.'), culture);
                        if (!(Math.Abs(actual - double.Parse(expected, culture)) <= 0.05))
                            throw new Exception($"MrPos regression: {actual} vs {expected}");
                    }
                    if ((int)table["count"]! == 0) throw new Exception("Empty design output: " + key);
                }
                if (sample && !sampledRequests.SetEquals(names.Select(x => (string)x!)))
                    throw new Exception("Missing midspan output for at least one sampled request");
                if (keys.Length < 2) throw new Exception("Missing bridge design result tables");
                return;
            }
            if (suite is "--generate" or "--generate-frame")
            {
                await Api("PropMaterial.SetMaterial","TestSteel",1);
                await Api("PropFrame.SetRectangle","R","TestSteel",0.3,0.2);
                var sections=await Api("PropFrame.GetNameList");
                var request=new JsonObject { ["kind"]=suite=="--generate"?"truss":"frame",["width"]=4,["height"]=3,["bays"]=2,
                    ["section"]=(string)sections["MyName"]![0]! };
                var preview=await Call("preview_structure",request);
                request["approved_plan"]=(string)preview["approved_plan"]!;
                var created=await Call("generate_structure",request);
                if (created["frames"]!.AsArray().Count!=(suite=="--generate"?9:5)) throw new Exception("Missing generated members");
                return;
            }
            await Call("snapshot_model_state");
            var frame = await Api("FrameObj.AddByCoord", 0, 0, 0, 0, 0, 3, "");
            string member = (string)frame["Name"]!;
            var points = await Api("FrameObj.GetPoints", member);
            string bottom = (string)points["Point1"]!, top = (string)points["Point2"]!;
            await Api("PointObj.SetRestraint", bottom, new[] { true, true, true, true, true, true });
            const string load = "CSIXTEST";
            await Api("LoadPatterns.Add", load, 8, 0, true);
            await Api("PointObj.SetLoadForce", top, load, new[] { 10d, 0, -20, 0, 0, 0 }, true);
            if(suite=="--stories")
            {
                Console.WriteLine(await Call("stories"));
                Console.WriteLine(await Api("Diaphragm.GetNameList"));
                await Api("Diaphragm.SetDiaphragm","CSIXD",false);
                await Api("PointObj.SetDiaphragm",top,3,"CSIXD");
                var upper=await Api("FrameObj.AddByCoord",0,0,3,0,0,6,"");
                string roof=(string)(await Api("FrameObj.GetPoints",(string)upper["Name"]!))["Point2"]!;
                await Api("PointObj.SetDiaphragm",roof,3,"CSIXD");
                await Api("PointObj.SetLoadForce",roof,load,new[]{5d,0,0,0,0,0},true);
                await Call("save_model",new {path});
                await Call("run_analysis",new {cases=new[]{load,"Modal"}});
                var review=await Call("audit_story_results",new {@case=load,direction="X",modal_case="Modal"});
                Console.WriteLine(review);
                var floors=review["stories"]!.AsArray();
                if ((bool?)review["available"]!=true || floors.Count!=2 || (int?)review["mode_count"] is not >0)
                    throw new Exception("Missing story or modal evidence");
                foreach(var level in floors)
                {
                    var name=(string)level!["story"]!["StoryNames"]!;
                    double z=(double)level["story"]!["StoryElevations"]!;
                    if ((name,z) is not (("Story1",3) or ("Story2",6)) || (string?)level["assigned"]?[0]!="CSIXD" ||
                        (string?)level["center_diaphragms"]?[0]!="CSIXD") throw new Exception("Story identity mismatch");
                    JsonArray Rows(string key)=>level["tables"]!.AsArray().Single(t=>(string?)t!["key"]==key)!["rows"]!.AsArray();
                    foreach(var row in Rows("Story Drifts"))
                        if((string?)row!["Values"]!["Direction"]!="X" || (string?)row["Values"]!["OutputCase"]!=load)
                            throw new Exception("Wrong drift direction or case");
                    var bottomRow=Rows("Story Forces").Single(r=>(string?)r!["Values"]!["Location"]=="Bottom")!["Values"]!;
                    double V(string key)=>double.Parse(bottomRow[key]!.ToString().Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                    if(Math.Abs(Math.Abs(V("VX"))-(z==3?15:5))>0.001 || Math.Abs(Math.Abs(V("MY"))-(z==3?60:15))>0.001)
                        throw new Exception("Story force mismatch");
                }
                return;
            }
            if (suite=="--sap-members")
            {
                await Api("FrameObj.SetTCLimits",member,true,0d,false,0d);
                var info=await Call("inspect_sap_member",new {name=member,design="concrete_beam"});
                Console.WriteLine(info);
                if ((int?)info["hinge_assignments"]?["NumberHinges"]!=0 || (string?)info["axial_behavior"]!="tension_only" || (bool?)info["design_available"]!=false)
                    throw new Exception("Unexpected axial limit or design availability");
                await Api("PropMaterial.SetMaterial","TestSteel",1);
                await Api("PropCable.SetProp","CableSec","TestSteel",0.002);
                var cable=await Api("CableObj.AddByCoord",0,0,0,4,0,3,"","CableSec");
                var data=await Call("inspect_sap_member",new {kind="cable",name=(string)cable["Name"]!});
                Console.WriteLine(data);
                if (!data["section"]!.ToJsonString().Contains("CableSec") || data["points"]?["Point1"]==null || data["geometry"]==null)
                    throw new Exception("Cable data missing");
                return;
            }
            if (suite=="--sap-results")
            {
                await Api("RespCombo.Add","STRENGTH",0);
                await Api("RespCombo.SetCaseList","STRENGTH",0,load,1d);
                await Api("DesignSteel.SetComboStrength","STRENGTH",true);
                await Api("Results.Setup.SetOptionDirectHist",2);
                const string buck="BUCK", push="PUSH", hist="HISTORY";
                await Api("PointObj.SetMass",top,new[]{1d,1,1,0,0,0});
                await Api("LoadCases.Buckling.SetCase",buck);
                await Api("LoadCases.Buckling.SetParameters",buck,2,1e-8);
                await Api("LoadCases.Buckling.SetLoads",buck,1,new[]{"Load"},new[]{load},new[]{1d});
                await Api("LoadCases.StaticNonlinear.SetCase",push);
                await Api("LoadCases.StaticNonlinear.SetLoads",push,1,new[]{"Load"},new[]{load},new[]{1d});
                await Api("LoadCases.StaticNonlinear.SetResultsSaved",push,true,5,15,true);
                await Api("Func.FuncTH.SetUser","PULSE",4,new[]{0d,0.1,0.2,0.3},new[]{0d,1,-1,0});
                await Api("LoadCases.DirHistLinear.SetCase",hist);
                await Api("LoadCases.DirHistLinear.SetTimeStep",hist,30,0.01);
                await Api("LoadCases.DirHistLinear.SetLoads",hist,1,new[]{"Load"},new[]{load},new[]{"PULSE"},new[]{1d},new[]{1d},new[]{0d},new[]{"Global"},new[]{0d});
                await Call("save_model",new {path});
                var solved=await Call("run_analysis",new {cases=new[]{load,buck,push,hist}});
                if ((int?)solved["finished"]!=4) throw new Exception("Expected four finished cases");
                var modes=(await Call("get_buckling_factors",new {@case=buck}))["modes"]!.AsArray();
                var native=(await Call("get_buckling_modes"))["tables"]![0]!["rows"]!.AsArray();
                if (modes.Count!=2 || native.Count!=2) throw new Exception("Missing modes");
                for(int i=0;i<2;i++)
                {
                    var values=native[i]!["values"]!;
                    double factor=double.Parse(values["ScaleFactor"]!.ToString().Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                    if (values["OutputCase"]!.ToString()!=buck || (double)modes[i]!["StepNum"]! != i+1 ||
                        Math.Abs((double)modes[i]!["Factor"]!-factor)>5.01e-7) throw new Exception("Buckling factor mismatch");
                }
                async Task<int> Option(string option) => (int)(await Api("Results.Setup.GetOption"+option))["Value"]!;
                int direct=await Option("DirectHist"), nonlinear=await Option("NLStatic");
                var history=await Call("get_time_history_envelope",new {@case=hist,joint=top});
                var curve=await Call("get_pushover_steps",new {@case=push,joint=top});
                var steps=curve["steps"]!.AsArray();
                Console.WriteLine(history);
                if (steps.Count<2 || (double)steps[^1]!["U1"]!<=0 || Math.Abs((double)steps[^1]!["FX"]!+10)>1e-6 ||
                    Math.Abs((double)steps[^1]!["FZ"]!-20)>1e-6) throw new Exception("Incorrect final equilibrium");
                if (direct!=await Option("DirectHist") || nonlinear!=await Option("NLStatic")) throw new Exception("Output settings changed");
                var info=await Call("inspect_sap_member",new {name=member,design="steel"});
                if ((bool?)info["design_available"]!=false) throw new Exception("Unexpected design results");
                var raw=(await Call("get_results",new {function="joint_displ",item_type="Object",name=top,cases=new[]{hist}}))["rows"]!.AsArray();
                if (raw.Count!=31 || (int?)history["row_count"]!=raw.Count) throw new Exception("History length mismatch");
                var series=raw.Select(r=>(double)r!["U1"]!).ToArray();
                var controls=history["controls"]!.AsArray();
                foreach(int i in new[]{0,1})
                {
                    var control=controls[i]!;
                    double expected=i==0?series.Min():series.Max();
                    int index=Array.IndexOf(series,expected);
                    if ((double)control["Value"]! != expected || (int)control["SourceRows"]![0]! != index+1 ||
                        Math.Abs((double)control["Rows"]![0]!["StepNum"]!-index*0.01)>1e-8 ||
                        (double)control["Rows"]![0]!["U3"]! != (double)raw[index]!["U3"]!)
                        throw new Exception("Incorrect history control");
                }
                Console.WriteLine(await Call("run_design",new {kind="steel",confirm_execution=true}));
                var steel=await Call("inspect_sap_member",new {name=member,design="steel"});
                Console.WriteLine(steel);
                var summary=await Call("get_frame_design_results",new {limit=1});
                Console.WriteLine(summary);
                var result=steel["design_rows"]![0]!;
                var table=summary["tables"]![0]!["rows"]![0]!["values"]!;
                double ratio=double.Parse(table["Ratio"]!.ToString().Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                if ((bool?)steel["design_available"]!=true || (string?)result["ComboName"]!="STRENGTH" ||
                    (string?)table["Combo"]!="STRENGTH" || (string?)table["Frame"]!=member ||
                    Math.Abs((double)result["Ratio"]!-ratio)>5.01e-6)
                    throw new Exception("Steel design summary mismatch");
                return;
            }
            if (suite == "--inspection")
            {
                await Api("PropMaterial.SetMaterial","CSIXSteel",1);
                await Api("PropMaterial.SetWeightAndMass","CSIXSteel",1,77d);
                await Api("PropFrame.SetRectangle","CSIXRect","CSIXSteel",0.3,0.2);
                await Api("FrameObj.SetSection",member,"CSIXRect");
                await Api("FrameObj.SetEndLengthOffset",member,false,0.1,0.2,0d);
                var selection=await Call("get_selection");
                string session=(string)selection["provenance"]!["model_session"]!;
                try
                {
                    await Call("select_objects",new {model_session=Guid.NewGuid(),frames=new[]{member}});
                    throw new Exception("Accepted stale session");
                }
                catch(Exception e) when(e.Message.Contains("different model session")) { }
                if((await Call("get_selection"))["selection"]!.AsArray().Count!=0) throw new Exception("Stale selection applied");
                foreach(bool selected in new[]{true,false})
                {
                    var response=await Call("select_objects",new {model_session=session,frames=new[]{member},selected});
                    if(response["selection"]!.AsArray().Count!=(selected?1:0)) throw new Exception("Selection mismatch");
                }
                foreach(var plane in new[]{"XZ","YZ","XY"})
                {
                    var view=await Call("render_frame_view",new {plane,frames=new[]{member}});
                    var xml=System.Xml.Linq.XElement.Parse((string)view["svg"]!);
                    if(xml.Descendants().Count(e=>e.Name.LocalName=="line")!=1) throw new Exception("Missing frame projection");
                }
                if ((await Call("get_selection"))["selection"]!.AsArray().Count!=0) throw new Exception("Projection changed selection");
                var profile=await Call("get_model_profile");
                var distance=await Call("measure_distance",new {first=bottom,second=top});
                var quantities=await Call("material_takeoff");
                Console.WriteLine(quantities);
                var levels=await Call("group_by_elevation",new {tolerance=0.001});
                var region=await Call("inspect_model_region",new {bounds=new[]{-1,-1,1,1,1,2}});
                if ((int?)profile["frames"]!=1 || (double?)distance["distance"]!=3 ||
                    Math.Abs((double)quantities["knownVolume"]!-0.18)>1e-7 ||
                    Math.Abs((double)quantities["by_section"]![0]!["known_weight"]!-13.86)>1e-6 ||
                    Math.Abs((double)quantities["rows"]![0]!["offsets"]!["Length1"]!-0.1)>1e-6 ||
                    (double?)quantities["totalLength"]!=3 || (int?)quantities["count"]!=1 ||
                    levels["groups"]!.AsArray().Count!=2 || region["rows"]!.AsArray().Count!=1)
                    throw new Exception("Spatial inspection mismatch");
                var area = await Api("AreaObj.AddByCoord", 3, new double[]{0,3,0}, new double[]{0,0,3}, new double[]{3,3,3}, "");
                // The ETABS fixture supports an explicit opening. Other products retain a regular area.
                if(product.IsEtabs) await Api("AreaObj.SetOpening",(string)area["Name"]!,true,0);
                await Api("PropMaterial.SetWeightAndMass","CSIXSteel",1,0d);
                var excluded=await Call("material_takeoff",new {inspect_openings=true});
                Console.WriteLine(excluded);
                if((int?)excluded["excluded_areas"]!=1 || (int?)excluded["excluded_openings"]!=(product.IsEtabs?1:0) ||
                    (int?)excluded["unknown_openings"]!=(product.IsEtabs?0:1) || (int?)excluded["incomplete"]!=1 ||
                    (int?)excluded["by_section"]![0]!["missing_weight"]!=1 || excluded["rows"]![0]!["estimated_weight"]!=null)
                    throw new Exception("Opening or missing unit weight mismatch");
                var isolated = await Api("PointObj.AddCartesian", 5d, 5d, 5d, "");
                var areaInfo = await Call("get_object_properties", new {kind="area",name=(string)area["Name"]!});
                Console.WriteLine(areaInfo);
                if (areaInfo["rows"]![0]!["joints"]!.AsArray().Count != 3) throw new Exception("Area joint count");
                var query = await Call("query_objects", new {kind="point", bounds=new[]{4,4,4,6,6,6}});
                if ((string?)query["rows"]?[0]?["name"] != (string?)isolated["Name"]) throw new Exception("Point filter");
                foreach (var check in new[]{"check_connectivity","check_restraints","find_unconnected_objects","find_duplicate_objects"})
                {
                    var result = await Call(check);
                    if ((int?)result["topology"]?["isolated_count"] != 1 || (int?)result["topology"]?["component_count"] != 2)
                        throw new Exception("Disconnected component not found: " + result);
                }
                var assigned = await Call("check_load_assignments");
                if ((int?)assigned["loads"]?["counts"]?[load]!=1) throw new Exception("Missing force");
                return;
            }
            if (suite == "--advanced")
            {
                const string nl = "CSIXNL", rs = "CSIXRS";
                var modal = product.IsEtabs ? "Modal" : "CSIXMODES";
                await Api("PointObj.SetMass", top, new[] { 1d, 1, 1, 0, 0, 0 });
                await Api("PointObj.SetLoadForce", top, load, new[] { 10d, 0, -20, 0, 0, 0 }, true);
                await Api("LoadCases.StaticNonlinear.SetCase", nl);
                await Api("LoadCases.StaticNonlinear.SetGeometricNonlinearity", nl, 1);
                if (product.IsEtabs)
                {
                    var controls = await Api("LoadCases.StaticNonlinear.GetSolControlParameters", nl);
                    controls["Name"] = nl;
                    controls["TolConvD"] = 1e-7;
                    var updated = await Call("call_api", new { path = "LoadCases.StaticNonlinear.SetSolControlParameters", args = controls });
                    if (!(bool)updated["ok"]!) throw new Exception("Solver controls rejected");
                }
                await Api("LoadCases.StaticNonlinear.SetLoads", nl, 1, new[] { "Load" }, new[] { load }, new[] { 1d });
                await Api("LoadCases.ModalEigen.SetCase", modal);
                await Api("LoadCases.ModalEigen.SetNumberModes", modal, 3, 1);
                var functions = await Api("Func.GetNameList");
                var spectrum = functions["MyName"]!.AsArray().Select(x => (string)x!)
                    .Single(n => n.Equals("UNIFRS", StringComparison.OrdinalIgnoreCase));
                await Api("LoadCases.ResponseSpectrum.SetCase", rs);
                await Api("LoadCases.ResponseSpectrum.SetModalCase", rs, modal);
                await Api("LoadCases.ResponseSpectrum.SetLoads", rs, 1, new[] { "U1" }, new[] { spectrum },
                    new[] { 1d }, new[] { "Global" }, new[] { 0d });
                await Call("save_model", new { path });
                var requested = new[] { nl, modal, rs };
                var solved = await Call("run_analysis", new { cases = requested });
                foreach (var key in requested)
                    if ((string?)solved["cases"]?[key] != "finished")
                    {
                        foreach (var log in temp.GetFiles("*.log"))
                            Console.WriteLine(string.Join("\n", File.ReadLines(log.FullName).TakeLast(85)));
                        throw new Exception("Unfinished case " + key);
                    }
                var modes = await Call("modal_summary", new { cases = new[] { modal } });
                var first = modes["cases"]![0]!;
                if ((string?)first["name"] != modal || (int)first["modes"]! < 1 ||
                    !((double)first["first_period_s"]! > 0) || !((double)first["sum_ux"]! > 0) ||
                    Math.Abs((double)first["first_period_s"]! * (double)first["first_frequency_hz"]! - 1) > 1e-9)
                    throw new Exception("Invalid modal summary");
                if ((bool?)solved["requested_cases_finished"] != true)
                    throw new Exception("Incorrect requested case summary");
                foreach (var key in new[] { nl, rs })
                {
                    var results = await Call("get_results", new { function = "base_react", cases = new[] { key } });
                    double fx = (double)results["rows"]!.AsArray().Last()!["FX"]!;
                    if (!double.IsFinite(fx) || (key == nl ? Math.Abs(fx + 10) > 1e-3 : Math.Abs(fx) < 1e-8))
                        throw new Exception("Unexpected base shear for " + key);
                }
                return;
            }
            var diff = await Call("diff_model_state");
            if ((int?)diff["changed"]?["frames_count"]?["after"] != 1) throw new Exception("Frame diff missing");
            await Call("save_model", new { path });
            if (!File.Exists(path)) throw new Exception("Missing saved model");
            var cases = new[] { load };
            foreach (double force in new[] { 10d, 25d })
            {
                if (force != 10)
                {
                    // Reopen the solved model without discarding analysis files.
                    await Call("save_model", new { path });
                    if (product.IsEtabs && suite == "--live")
                    {
                        // Exercise a cold reopen. ETABS can keep analysis files open in the first process.
                        await Call("disconnect", new { close_app = true });
                        var fresh = await Call("connect", new { mode = "start", visible = false,
                            program_path = Path.Combine(com.InstallDir, product.ProcessName + ".exe") });
                        if ((bool?)fresh["started_here"] != true) throw new Exception("Expected a fresh ETABS process");
                    }
                    var sidecar = new FileInfo(Path.ChangeExtension(path, ".Y_"));
                    if (product.IsEtabs && (!sidecar.Exists || sidecar.Length == 0))
                        throw new Exception("ETABS lost the solved .Y_ file before reopen");
                    var reopened = await Call("open_model", new { path });
                    sidecar.Refresh();
                    if (product.IsEtabs)
                    {
                        if (!sidecar.Exists || (bool?)reopened["model_locked"] != true)
                            throw new Exception("ETABS did not preserve solved model state");
                        await Call("verify_analysis", new { cases, units = "kN_m_C", references = new[]
                        {
                            new { @case = load, column = "FX", expected = -10d, tolerance = 1e-5 },
                            new { @case = load, column = "MY", expected = -30d, tolerance = 1e-5 }
                        }});
                        Console.WriteLine($"Verified saved ETABS reactions before reanalysis, Y_ bytes: {sidecar.Length}");
                    }
                    Console.WriteLine($"Reopened in {reopened["present_units"]} (database {reopened["database_units"]})");
                    var coord = await Api("PointObj.GetCoordCartesian", top);
                    Console.WriteLine(coord);
                    if (!double.IsFinite((double)coord["Z"]!) || Math.Abs((double)coord["Z"]! - 3) > 1e-6)
                        throw new Exception("Frame height changed on reopen");
                    if (!string.Equals((string?)reopened["model_file"], path, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Wrong reopened path");
                    await Call("set_model_locked", new { locked = false });
                    await Api("PointObj.SetLoadForce", top, load, new[] { force, 0, 0, 0, 0, 0 }, true);
                    await Call("save_model", new { path });
                }
                var ready = await Call("preflight_check", new { intent = "analysis" });
                if ((bool?)ready["can_proceed"] != true) throw new Exception("Preflight failed: " + ready);
                var analysis = await Call("run_analysis", new { cases });
                if (suite == "--probe-static")
                {
                    foreach(var t in (await Call("list_tables"))["tables"]!.AsArray()) Console.WriteLine("TABLE "+t!["TableKey"]);
                    Console.WriteLine(await Call("get_results",new {function="joint_react",cases}));
                    foreach(var (fn,arg) in new[]{("LoadCases.GetTypeOAPI_1",load),("LoadCases.StaticLinear.GetLoads",load),("LoadPatterns.GetSelfWTMultiplier",load),("PointObj.GetLoadForce",top),("PointObj.GetTransformationMatrix",bottom),("FrameObj.GetLoadDistributed",member)})
                        try { Console.WriteLine((await Api(fn,arg)).ToJsonString()); } catch(Exception e){Console.WriteLine(e.Message);}
                    return;
                }
                if ((string?)analysis["cases"]?[load] != "finished") throw new Exception("Solver failed");
                if (force == 10)
                {
                    var modelAudit = await Call("audit_structural_model");
                    Console.WriteLine("AUDIT " + modelAudit.ToJsonString());
                    if ((int?)modelAudit["topology"]?["component_count"] != 1 ||
                        (int?)modelAudit["loads"]?["counts"]?[load] != 1 ||
                        (int?)modelAudit["topology"]?["components"]?[0]?["restrained_joints"] != 1)
                        throw new Exception("Incorrect structural audit");
                    var properties = await Call("get_object_properties", new { kind = "frame", name = member });
                    Console.WriteLine("FRAME " + properties.ToJsonString());
                    var info = properties["rows"]![0]!;
                    var matches = await Call("query_objects", new { kind = "frame", section = (string)info["section"]!,
                        material = (string)info["material"]!, bounds = new[] { -1, -1, 2, 1, 1, 4 } });
                    if ((string?)matches["rows"]?[0]?["name"] != member) throw new Exception("Frame filter failed");
                    var props = await Api("PropFrame.GetSectProps", (string)info["section"]!);
                    var elastic = await Api("PropMaterial.GetMPIsotropic", (string)info["material"]!);
                    Console.WriteLine($"SECTION {props.ToJsonString()} ELASTIC {elastic.ToJsonString()}");
                    double ea = (double)props["Area"]! * (double)elastic["E"]!;
                    var displacement = await Call("get_results", new { function="joint_displ", item_type="Object", name=top, cases });
                    var axial = await Call("get_results", new { function="frame_force", item_type="Object", name=member, cases });
                    var controls=await Call("get_force_envelope",new {name=member,scope="Object",cases,components=new[]{"P"}});
                    var critical=await Call("get_critical_results",new {name=top,scope="Object",cases,function="JointDispl",components=new[]{"U3"}});
                    if (controls["controls"]!.AsArray().Count!=2 ||
                        controls["controls"]!.AsArray().Any(x=>Math.Abs((double)x!["Value"]!+20)>1e-5) ||
                        (double)critical["controls"]![0]!["Value"]! != (double)displacement["rows"]![0]!["U3"]!)
                        throw new Exception("Signed control mismatch");
                    double dz = (double)displacement["rows"]![0]!["U3"]!;
                    Console.WriteLine($"AXIAL displacement {dz:R} expected {-60/ea:R}");
                    if (!(ea > 0 && double.IsFinite(ea) && Math.Abs(dz + 60 / ea) <= (60 / ea) * 1e-4) ||
                        axial["rows"]!.AsArray().Count == 0 || axial["rows"]!.AsArray().Any(r=>!(Math.Abs((double)r!["P"]! + 20)<1e-5)))
                        throw new Exception("Axial benchmark failed");
                    var joint = await Call("get_object_properties", new { kind = "point", name = top });
                    if ((int?)joint["rows"]?[0]?["forces"]?["NumberItems"] != 1) throw new Exception("Joint forces missing");
                    const string caseSelection = "DatabaseTables.GetLoadCasesSelectedForDisplay";
                    var displayed = await Api(caseSelection);
                    Console.WriteLine("DISPLAY "+displayed.ToJsonString());
                    await Call("get_table", new {table_key="Analysis Messages", load_cases=cases});
                    if (!JsonNode.DeepEquals(displayed,await Api(caseSelection))) throw new Exception("Table selection changed");
                    var diag = await Call("get_solver_diagnostics");
                    Console.WriteLine("SOLVER " + diag.ToJsonString());
                    if ((int?)diag["cases"]?[load] != 4 || (bool?)analysis["solver_messages"]?["available"] != true) throw new Exception("Solver diagnostics failed");
                    await Call("get_design_summary");
                }
                var previous = await Api("Results.Setup.GetCaseSelectedForOutput", load);
                var reactions = await Call("get_results", new { function = "base_react", cases });
                var verified = await Call("verify_analysis", new { cases, units = "kN_m_C", references = new[]
                {
                    new { @case = load, column = "FX", expected = -force, tolerance = 1e-5 },
                    new { @case = load, column = "MY", expected = -3 * force, tolerance = 1e-5 }
                }});
                if ((int?)verified["references_checked"] != 2) throw new Exception("Missing verification");
                Console.WriteLine(verified["comparisons"]!.ToJsonString());
                var row = reactions["rows"]![0]!;
                if ((string?)row["LoadCase"] != load || Math.Abs((double)row["FX"]! + force) > 1e-5 ||
                    Math.Abs((double)row["ParamMy"]! + 3 * force) > 1e-5) throw new Exception("Unexpected reaction");
                if (!JsonNode.DeepEquals(previous, await Api("Results.Setup.GetCaseSelectedForOutput", load)))
                    throw new Exception("Changed output selection");
                var again = await Call("get_results", new { function = "base_react", cases });
                if (!JsonNode.DeepEquals(reactions["rows"], again["rows"]))
                    throw new Exception("Lost the selected output case");
                var summary = await Call("summarize_results", new { function = "base_react", cases });
                if (Math.Abs((double)summary["envelope"]!["FX"]!["abs_max"]! - force) > 1e-5)
                    throw new Exception("Unexpected envelope");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            throw;
        }
        finally
        {
            try
            {
                if (connected)
                {
                    // A failed fixture can still be unsaved. Keep cleanup confined to our own process.
                    if (plugin == null)
                    {
                        var state = await Call("status");
                        if (state["started_here"]?.GetValue<bool>() == true && string.IsNullOrWhiteSpace((string?)state["model_file"]) && !File.Exists(path))
                            await Call("save_model", new { path });
                    }
                    var closed = await Call("disconnect", new { close_app = plugin == null });
                    if (plugin == null && (bool?)closed["application_closed"] != true) throw new Exception("Test instance did not close");
                }
            }
            finally
            {
                server.StandardInput.Close();
                if (plugin != null)
                {
                    plugin.StandardInput.Close();
                    await plugin.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
                    if (plugin.ExitCode != 0) throw new Exception("Test host failed");
                }
                await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                if (server != initialServer) server.Dispose();
            }
            temp.Delete(recursive: true);
        }
    }

    static async Task WaitForDesign(Process process, string requests, int seconds)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler stop = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += stop;
        try
        {
            string? value = Environment.GetEnvironmentVariable("CSIX_DESIGN_TIMEOUT_SEC");
            if (value != null && (!int.TryParse(value, out seconds) || seconds is < 1 or > 86400))
                throw new ArgumentException("CSIX_DESIGN_TIMEOUT_SEC must be 1..86400");
            var clock = Stopwatch.StartNew();
            var done = process.WaitForExitAsync();
            while (!done.IsCompleted)
            {
                var left = TimeSpan.FromSeconds(seconds) - clock.Elapsed;
                if (left <= TimeSpan.Zero)
                    throw new TimeoutException($"Design PID {process.Id} exceeded {seconds}s for {requests}. Inspect CSI logs and check for modal prompts.");
                await Task.WhenAny(done, Task.Delay(left.TotalSeconds > 15 ? TimeSpan.FromSeconds(15) : left, cancel.Token));
                cancel.Token.ThrowIfCancellationRequested();
                process.Refresh();
                try
                {
                    if (!process.HasExited)
                        Console.WriteLine($"Design PID {process.Id} {requests} elapsed={clock.Elapsed} CPU={process.TotalProcessorTime} window={process.MainWindowTitle}");
                }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await done;
        }
        finally
        {
            Console.CancelKeyPress -= stop;
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
