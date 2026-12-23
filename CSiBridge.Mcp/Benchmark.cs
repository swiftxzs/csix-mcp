using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class Benchmark
{
    static readonly HashSet<string> Allowed = [.. WorkflowSuggestions.Allowed, "get_table", "get_results", "list_tables", "table_fields",
        "get_model_context", "get_force_envelope", "get_critical_results", "verify_analysis", "modal_summary"];

    // Nearest rank. A tail percentile needs enough samples to differ from the maximum.
    internal static double? Percentile(IReadOnlyCollection<double> values, double p) =>
        values.Count == 0 || p > .5 && values.Count < Math.Ceiling(1 / (1 - p) - 1e-9) ? null
            : values.Order().ElementAt((int)Math.Ceiling(p * values.Count - 1e-9) - 1);

    sealed class Memory : IDisposable
    {
        readonly Process process = Process.GetCurrentProcess();
        readonly System.Threading.Timer timer;
        readonly object gate = new();
        internal long Heap, Private;
        internal Memory()
        {
            Sample();
            timer = new System.Threading.Timer(_ => Sample(), null, 5, 5);
        }
        internal void Sample()
        {
            lock (gate)
            {
                process.Refresh();
                Heap = Math.Max(Heap, GC.GetTotalMemory(false));
                Private = Math.Max(Private, process.PrivateMemorySize64);
            }
        }
        public void Dispose()
        {
            using var done = new ManualResetEvent(false);
            timer.Dispose(done);
            done.WaitOne();
            Sample();
            process.Dispose();
        }
    }

    internal static void Register(McpServer server, string product) => Register(server, () => product);

    internal static void Register(McpServer server, Func<string> productProvider) => server.AddTool(new McpToolDef
    {
        Name = "benchmark_tools", Toolset = "inspection", ReadOnly = true,
        Description = "Time a permitted read-only tool with fixed inputs, including UTF-8 JSON serialization. No warmup. " +
            "Reports first and repeat latency, response size, rows, failures, cache use and gateway memory. A csv_path in args is replaced by temporary files.",
        InputSchema = SchemaBuilder.Object(new()
        {
            ["tool"] = Str("Read-only tool", Allowed.Order().ToArray()), ["args"] = SchemaBuilder.Object(),
            ["runs"] = Int("1 to 100. p95 needs 20 successful runs and p99 needs 100.", 3)
        }, ["tool"]),
        Handler = async a =>
        {
            var tool = (string)a["tool"]!;
            int runs = (int?)a["runs"] ?? 3;
            if (!Allowed.Contains(tool) || runs is < 1 or > 100 || !server.TryGetTool(tool, out var def) || !def.ReadOnly)
                throw new ArgumentException("Expected an enabled read-only tool and 1..100 runs");
            List<double> times = [];
            List<int> bytes = [];
            List<string> errors = [];
            var cache = new Dictionary<string, int>();
            long? rows = null, exported = null;
            string? method = null;
            GC.Collect();
            long heap = GC.GetTotalMemory(true), allocated = GC.GetTotalAllocatedBytes(true);
            long before;
            using (var self = Process.GetCurrentProcess()) before = self.PrivateMemorySize64;
            var memory = new Memory();
            try
            {
                for (int i = 0; i < runs; i++)
                {
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    var input = a["args"]?.DeepClone().AsObject() ?? new JsonObject();
                    string? file = null;
                    if (input["csv_path"] != null)
                        input["csv_path"] = file = Path.Combine(Path.GetTempPath(), $"csix-benchmark-{Guid.NewGuid():N}.csv");
                    try
                    {
                        var clock = Stopwatch.StartNew();
                        var result = await server.InvokeToolInternalAsync(tool, input);
                        int size = JsonSerializer.SerializeToUtf8Bytes(result).Length;
                        double elapsed = clock.Elapsed.TotalMilliseconds;
                        times.Add(elapsed);
                        bytes.Add(size);
                        if (result is Dictionary<string, object?> map)
                        {
                            if (map.GetValueOrDefault("total_rows") is int n) rows = n;
                            method = map.GetValueOrDefault("export_method") as string ?? method;
                            if (map.GetValueOrDefault("cache") is { } info &&
                                (string?)JsonSerializer.SerializeToNode(info)?["status"] is string status)
                                cache[status] = cache.GetValueOrDefault(status) + 1;
                        }
                        if (file != null && File.Exists(file)) exported = new FileInfo(file).Length;
                    }
                    catch (Exception e) when (!StaExecutor.Token.IsCancellationRequested) { errors.Add(McpServer.SafeMessage(e)); }
                    finally { if (file != null) File.Delete(file); }
                }
            }
            finally { memory.Dispose(); }
            var repeat = times.Skip(1).ToArray();
            return new
            {
                product = productProvider(), tool, runs, failures = errors.Count, errors, rows, bytes, elapsed_ms = times,
                p50_ms = Percentile(times, .5), p95_ms = Percentile(times, .95), p99_ms = Percentile(times, .99),
                first_ms = times.Count > 0 ? times[0] : (double?)null, repeat_p50_ms = Percentile(repeat, .5),
                cache, export_method = method, exported_bytes = exported,
                gateway_memory = new
                {
                    allocated_bytes = GC.GetTotalAllocatedBytes(true) - allocated,
                    peak_managed_growth_bytes = memory.Heap - heap,
                    peak_private_growth_bytes = memory.Private - before
                },
                scope = "Gateway process only. CSI application memory is excluded."
            };
        }
    });
}
