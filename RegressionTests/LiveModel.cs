using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using System.Diagnostics;

internal static class LiveModel
{
    public static async Task Run(ProductConfig product, string suite)
    {
        if (!product.IsBridge && suite is "--bridge" or "--design" or "--design-full" or "--design-slab" or "--design-steel" or "--plugin")
            throw new ArgumentException("This test requires CSiBridge");
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "csix.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--product", product.Key, "--no-toast", "--tool-timeout-sec", "120" }
        };
        var hostPath = Path.GetFullPath("PluginTests/bin/Release/net8.0-windows/PluginTests.exe");
        if (suite == "--plugin" && !File.Exists(hostPath))
            throw new FileNotFoundException("Build PluginTests in Release and run from the repository root.", hostPath);
        using var server = Process.Start(start) ?? throw new Exception("Gateway launch failed");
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
            if (name == "run_analysis") arguments["confirm_execution"] = true;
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
            var reply = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(140))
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
            if (product.IsEtabs && suite == "--advanced")
            {
                await Call("new_blank_model", new { grid = new { NumberStorys = 1, TypicalStoryHeight = 3d,
                    BottomStoryHeight = 3d, NumberLinesX = 2, NumberLinesY = 2, SpacingX = 5d, SpacingY = 5d } });
                await Api("PropMaterial.SetMassSource", 1, 0);
            }
            else await Call("new_blank_model");
            var blank = await Call("status");
            if ((string?)blank["present_units"] != "kN_m_C") throw new Exception("Wrong model units");
            if (suite is "--bridge" or "--design" or "--design-full" or "--design-slab" or "--design-steel")
            {
                int secType = suite switch { "--design-slab" => 8, "--design-steel" => 9, _ => 2 };
                double spanLen = suite == "--design-slab" ? 12d : 24d;
                await Call("new_bridge_model", new { span_lengths = new[] { spanLen }, section_type = secType });
                var summary = await Call("bridge_summary");
                var name = (string)summary["bridge_objects"]![0]!["name"]!;
                // Use two segments on the box/steel and one on the short slab to bound the design run.
                if (suite is "--design-full" or "--design-slab" or "--design-steel")
                    await Call("update_bridge_object", new { name, same_parameters = false, max_deck_segment_length = 12d });
                else
                    await Call("update_bridge_object", new { name, same_parameters = false });
                // Composite steel I-girders require nonlinear staged-construction load cases (generate_nllc=true)
                // to populate non-composite Mdnc demands before Strength/Service superstructure design.
                await Call("generate_default_bridge_loads", new { name, generate_nllc = suite == "--design-steel" });
                var codes = await Call("bridge_design_codes");
                if (suite == "--design")
                {
                    await Call("save_model", new { path });
                    // Limit the short test to service stresses in the newly created fixture.
                    foreach (var request in codes["design_requests"]!.AsArray())
                    {
                        var label = (string)request!;
                        if (!label.StartsWith("Strength", StringComparison.OrdinalIgnoreCase)) continue;
                        var removed = await Call("call_api", new { path = "BridgeDesign.Request.Delete",
                            args = new[] { label }, confirm_destructive = true });
                        if (!(bool)removed["ok"]!) throw new Exception("Could not isolate the service request");
                    }
                }
                await Call("save_model", new { path });
                if (codes["design_requests"]!.AsArray().Count == 0) throw new Exception("No design requests");
                var before = await Api("BridgeDesign.GetRequestsSuper", name);
                Console.WriteLine(before);
                if ((int)before["NumberRequests"]! < 1) throw new Exception("No superstructure request");
                if (suite is "--design-full" or "--design-slab" or "--design-steel" &&
                    !before["RequestName"]!.AsArray().Any(x => ((string)x!).StartsWith("Strength", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Missing strength request");
                var analysis = await Call("run_analysis");
                if ((string?)analysis["cases"]?["MOVE1"] != "finished" || (int)analysis["failed"]! != 0)
                    throw new Exception("Bridge analysis failed");
                var cuts = await Call("get_bridge_super_cut_results", new { bridge_name = name, kind = "locations" });
                Console.WriteLine($"Bridge cuts: {cuts["cut_count"]}");
                if ((int)cuts["cut_count"]! == 0) throw new Exception("Missing bridge cuts");
                var forces = await Call("get_bridge_super_cut_results", new { bridge_name = name, kind = "forces",
                    cases = new[] { "MOVE1" }, cut_index = Math.Max(1, (int)cuts["cut_count"]! / 2) });
                Console.WriteLine(forces);
                if ((int)forces["count"]! < 2 || !forces["rows"]!.AsArray().Any(row =>
                    (string?)row!["LoadCase"] == "MOVE1" && Math.Abs((double)row["M3"]!) > 0))
                    throw new Exception("Missing moving load envelope");
                if (suite == "--bridge") return;
                await Call("save_model", new { path });
                await Call("disconnect", new { close_app = true });
                using var design = Process.Start(new ProcessStartInfo(Path.Combine(com.InstallDir, "CSiBridge.exe"))
                {
                    UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                    ArgumentList = { path, "/B", "P", "/C" }
                })!;
                Console.WriteLine($"Design process {design.Id}");
                try { await design.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(suite == "--design-full" ? 30 : 5)); }
                catch (TimeoutException)
                {
                    // This specific process was launched above on our disposable model.
                    if (!design.HasExited) design.Kill();
                    await design.WaitForExitAsync();
                    throw;
                }
                Console.WriteLine($"Design process exited {design.ExitCode}");
                if (design.ExitCode != 0) throw new Exception("CSiBridge design failed");
                await Call("connect", new { mode = "start", visible = false,
                    program_path = Path.Combine(com.InstallDir, "CSiBridge.exe") });
                await Call("open_model", new { path });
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
                foreach (var key in keys)
                {
                    var table = await Call("get_table", new { table_key = key, max_rows = 2,
                        csv_path = Path.Combine(temp.FullName, $"table-{id}.csv") });
                    Console.WriteLine($"{key}: {table["count"]} rows, first row {table["rows"]?[0]}");
                    if ((int)table["count"]! == 0) throw new Exception("Empty design output: " + key);
                }
                if (keys.Length < 2) throw new Exception("Missing bridge design result tables");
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
            await Api("PointObj.SetLoadForce", top, load, new[] { 10d, 0, 0, 0, 0, 0 }, true);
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
                    // Reopen a solved model so CSI has created its analysis sidecars.
                    await Call("save_model", new { path });
                    if (product.IsEtabs && suite == "--live")
                    {
                        // Exercise a cold reopen. ETABS can keep analysis files open in the first process.
                        await Call("disconnect", new { close_app = true });
                        var fresh = await Call("connect", new { mode = "start", visible = false,
                            program_path = Path.Combine(com.InstallDir, product.ProcessName + ".exe") });
                        if ((bool?)fresh["started_here"] != true) throw new Exception("Expected a fresh ETABS process");
                    }
                    var reopened = await Call("open_model", new { path });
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
                if ((string?)analysis["cases"]?[load] != "finished") throw new Exception("Solver failed");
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
                var again = await Call("get_results", new { function = "base_react" });
                if (!JsonNode.DeepEquals(reactions["rows"], again["rows"]))
                    throw new Exception("Lost the selected output case");
                var summary = await Call("summarize_results", new { function = "base_react" });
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
            }
            temp.Delete(recursive: true);
        }
    }
}
