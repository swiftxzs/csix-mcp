using System.Text.Json;
using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using System.Diagnostics;

internal static class LiveModel
{
    public static async Task Run(ProductConfig product)
    {
        using var com = new CsiBridgeCom(product);
        if (!com.IsAvailable) throw new Exception(com.InitError);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "csix.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--product", product.Key, "--no-toast", "--tool-timeout-sec", "120" }
        };
        using var server = Process.Start(start) ?? throw new Exception("Gateway launch failed");
        int noise = 0;
        var temp = Directory.CreateTempSubdirectory("csix-live-");
        string path = Path.Combine(temp.FullName, "test" + product.FileExt);
        Console.WriteLine($"{product.Key} test file {path}");
        int id = 0;
        async Task<JsonNode> Call(string name, object? input = null)
        {
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method = "tools/call",
                @params = new { name, arguments = input ?? new {} } });
            await server.StandardInput.WriteLineAsync(line);
            JsonNode response;
            while (true)
            {
                var reply = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(140))
                    ?? throw new Exception("Gateway exited");
                try { response = JsonNode.Parse(reply)!; break; }
                catch (JsonException) { Console.WriteLine($"Unexpected stdout: {reply}"); noise++; }
            }
            if ((int)response["id"]! != id) throw new Exception("Wrong response ID");
            var result = response["result"] ?? throw new Exception(response.ToJsonString());
            var data = JsonNode.Parse((string)result["content"]![0]!["text"]!)!;
            if (name is "connect" or "run_analysis" or "get_results" or "disconnect")
                Console.WriteLine($"{name} {data.ToJsonString()}");
            if ((bool)result["isError"]!) throw new Exception(data.ToJsonString());
            return data;
        }
        async Task<JsonNode> Api(string method, params object?[] args)
        {
            var data = await Call("call_api", new { path = method, args });
            if (!(bool)data["ok"]!) throw new Exception(method + " failed");
            return data["outputs"]!;
        }

        try
        {
            var status = await Call("connect", new { mode = "start", visible = false,
                program_path = Path.Combine(com.InstallDir, product.ProcessName + ".exe") });
            if (status["started_here"]?.GetValue<bool>() != true)
                throw new Exception("Expected a newly launched application.");
            if ((string?)status["present_units"] != "kN_m_C") throw new Exception("Wrong startup units");
            var blank = await Call("new_blank_model");
            if ((string?)blank["present_units"] != "kN_m_C") throw new Exception("Wrong model units");
            var frame = await Api("FrameObj.AddByCoord", 0, 0, 0, 0, 0, 3, "");
            string member = (string)frame["Name"]!;
            var points = await Api("FrameObj.GetPoints", member);
            string bottom = (string)points["Point1"]!, top = (string)points["Point2"]!;
            await Api("PointObj.SetRestraint", bottom, new[] { true, true, true, true, true, true });
            const string load = "CSIXTEST";
            await Api("LoadPatterns.Add", load, 8, 0, true);
            await Api("PointObj.SetLoadForce", top, load, new[] { 10d, 0, 0, 0, 0, 0 }, true);
            await Call("save_model", new { path });
            if (!File.Exists(path)) throw new Exception("Missing saved model");
            var reopened = await Call("open_model", new { path });
            if (!string.Equals((string?)reopened["model_file"], path, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Wrong reopened path");
            var cases = new[] { load };
            foreach (double force in new[] { 10d, 25d })
            {
                if (force != 10)
                {
                    await Call("set_model_locked", new { locked = false });
                    await Api("PointObj.SetLoadForce", top, load, new[] { force, 0, 0, 0, 0, 0 }, true);
                    await Call("save_model", new { path });
                }
                var analysis = await Call("run_analysis", new { cases });
                if ((string?)analysis["cases"]?[load] != "finished") throw new Exception("Solver failed");
                var reactions = await Call("get_results", new { function = "base_react", cases });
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
            if (noise != 0) throw new Exception("Non-JSON stdout");
        }
        finally
        {
            try
            {
                var closed = await Call("disconnect", new { close_app = true });
                if ((bool?)closed["application_closed"] != true) throw new Exception("Test instance did not close");
            }
            finally
            {
                server.StandardInput.Close();
                await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
            temp.Delete(recursive: true);
        }
        Console.WriteLine($"{product.Key} live test passed");
    }
}
