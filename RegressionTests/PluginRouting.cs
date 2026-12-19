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

    public static async Task Run(string root)
    {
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
