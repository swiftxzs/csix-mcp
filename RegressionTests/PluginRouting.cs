using CSiBridge.Mcp;
using Csix.Transport;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class PluginRouting
{
    private sealed class FakeModel
    {
        public int GetVersion(ref string Version)
        {
            Version = "offline";
            return 0;
        }
    }

    private static void CheckSelection()
    {
        void Expect(string mode, int? pid, int[] hosts, string expected)
        {
            var trace = new List<string>();
            var result = CsiBridgeCom.RouteConnection<string>(mode, pid,
                () =>
                {
                    trace.Add("discover");
                    return hosts.Select(id => new PluginInstanceInfo { Pid = id }).ToList();
                },
                host =>
                {
                    trace.Add($"probe-{host.Pid}");
                    return host.Pid == 1 ? null : $"plugin-{host.Pid}";
                },
                target => $"com-{target}", () => "start-com");
            trace.Add(result);
            if (string.Join(" ", trace) != expected)
                throw new Exception($"Expected {expected}, got {string.Join(" ", trace)}");
        }

        Expect("start", null, [2], "start-com");
        Expect("attach", null, [], "discover com-");
        Expect("attach", null, [1, 2, 3], "discover probe-1 probe-2 plugin-2");
        Expect("attach", null, [1], "discover probe-1 com-");
        Expect("attach", 3, [2, 3], "discover probe-3 plugin-3");
        Expect("attach", 1, [1, 2], "discover probe-1 com-1");
        Expect("attach", 4, [2, 3], "discover com-4");
        Console.WriteLine("Automatic transport selection, startup and PID fallback passed.");
    }

    public static async Task Run(string root)
    {
        CheckSelection();
        foreach (var product in ProductConfig.All)
        {
            var key = product.Key;
            int pid = Environment.ProcessId;
            var dir = Directory.CreateDirectory(Path.Combine(root, key + "-mcp-cs", "instances"));
            var file = Path.Combine(dir.FullName, $"{key}-{pid}.json");
            void Publish(string? label, string prefix, string token = "test") =>
                File.WriteAllText(file, JsonSerializer.Serialize(new
                    { product = label, pid, pipeName = $"{prefix}-mcp-{pid}", token }));
            void Expect(int count)
            {
                if (CsiBridgeCom.DiscoverPluginInstances(product, root).Count != count)
                    throw new Exception($"Unexpected {key} plugin discovery result");
            }

            Publish("unrelated", key);
            Expect(0);
            Publish(key, "other");
            Expect(0);
            Publish(key, key, "");
            Expect(0);
            Publish(null, key);
            Expect(product.IsBridge ? 1 : 0);
            Publish(key, key);
            Expect(1);
            File.WriteAllText(Path.Combine(dir.FullName, $"{key}-2147483647.json"),
                JsonSerializer.Serialize(new { product = key, pid = int.MaxValue,
                    pipeName = $"{key}-mcp-2147483647", token = "stale" }));
            Expect(1);

            var info = JsonNode.Parse(File.ReadAllText(file))!;
            info["expiresUtc"] = DateTimeOffset.UtcNow.AddMinutes(-1);
            File.WriteAllText(file, info.ToJsonString());
            Expect(0);
            Publish(key, key);
            var plugin = CsiBridgeCom.DiscoverPluginInstances(product, root).Single();
            plugin.PipeName = $"csix-test-{Guid.NewGuid():N}";
            using var pipe = new NamedPipeServerStream(plugin.PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var com = new CsiBridgeCom(product);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var path = product.IsEtabs ? "ETABSObject.SapModel.GetVersion" : "SapObject.SapModel.GetVersion";
            Task<InvokeResult> Send() => com.Sta.RunAsync(() => com.InvokeViaPluginPipe(plugin, path, null),
                TimeSpan.FromSeconds(5));
            var first = Send();
            await pipe.WaitForConnectionAsync(deadline.Token);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            async Task Reply(string? label)
            {
                var req = JsonNode.Parse((await reader.ReadLineAsync(deadline.Token))!)!;
                if ((string?)req["product"] != key || (string?)req["token"] != plugin.Token)
                    throw new Exception("Wrong plugin routing");
                var result = InProcessInvoker.Invoke(new FakeModel(), typeof(FakeModel),
                    (string)req["path"]!, req["args"]);
                result["requestId"] = req["requestId"]!.DeepClone();
                if (label != null) result["product"] = label;
                await writer.WriteLineAsync(result.ToJsonString());
            }
            await Reply(key);
            if ((string?)(await first).Outputs["Version"] != "offline") throw new Exception("Lost output");
            if (product.IsBridge)
            {
                plugin.Product = null;
                var legacy = Send();
                await Reply(null);
                await legacy;
            }
            var rejected = Send();
            await Reply("unrelated");
            try { await rejected; throw new Exception("Accepted wrong product response"); }
            catch (CsiError ex) when (ex.Message.Contains("does not match")) { }
            Console.WriteLine($"{key} offline plugin checks passed.");
        }
    }
}
