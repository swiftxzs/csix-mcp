using System.Text.Json.Nodes;
using CSiBridge.Mcp;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

if (args is ["--verification-inventory", var inventoryPath])
{
    ReleaseEvidence.Inventory(inventoryPath);
    return;
}
if (args is ["--unverified-reference",var failedReference,var failureReport])
{
    ReleaseEvidence.RecordFailure(failedReference,failureReport);
    return;
}
if (args is ["--verify-matrix", var matrixRoot])
{
    try { ReleaseEvidence.Validate(matrixRoot); }
    catch (Exception e)
    {
        Console.Error.WriteLine("Evidence check failed. "+e.Message);
        Environment.ExitCode=1;
    }
    return;
}
if (args is ["--published" or "--published-extra", var productKey, var destination])
{
    await PublishedChecks.Run(ProductConfig.Resolve(productKey), destination, args[0] == "--published-extra");
    return;
}
if (args is ["--compare-bridge", var completedId, var referenceFolder, var outputFolder])
{
    BridgeComparison.Run(completedId,referenceFolder,outputFolder);
    return;
}
if (args is ["--bridge-suite",var family,var fixtureId,var outputDir])
{
    await BridgeReference.Suite(family,fixtureId,outputDir);
    return;
}
if (args is ["--bridge-units", var unitId, var unitOutput])
{
    await BridgeComparison.Units(unitId,unitOutput);
    return;
}
if (args is ["--repartition", var referenceDir, var newSize, var reversed, var diagnosticDir])
{
    await BridgeReference.Repartition(referenceDir,int.Parse(newSize),bool.Parse(reversed),diagnosticDir);
    return;
}
if (args is ["--small-reference", var original, var size, var reverse])
{
    await BridgeReference.Small(original, int.Parse(size), bool.Parse(reverse));
    return;
}
if (args is ["--bridge-reference", var jobId, var timeLimit])
{
    await BridgeReference.Run(jobId, int.Parse(timeLimit));
    return;
}

if (args is ["--check-bridge-tables", .. var folders])
{
    BridgeEvidenceChecks.Replay(folders);
    return;
}

if (args is ["--installer", .. var rest])
{
    InstallerChecks.RunInstallerTests(rest.Length > 0 ? rest[0] : null);
    return;
}

if (args is ["--registration", var installer])
{
    InstallerChecks.RunPluginRegistrationTests(Path.GetFullPath(installer));
    return;
}

if (args is ["--plugin-build"])
{
    InstallerChecks.RunPluginBuildAndRegistrationTests();
    return;
}

if (args is [var suite, var productName] && (suite is "--stories" or "--sap-members" or "--sap-results" or "--generate" or "--generate-frame" or "--probe-static" or "--live" or "--advanced" or "--inspection" || LiveModel.IsBridgeSuite(suite)))
{
    await LiveModel.Run(ProductConfig.Resolve(productName), args[0]);
    Console.WriteLine($"{args[0]} {productName} passed.");
    return;
}

if (args is ["--review" or "--capture", var reviewProduct])
{
    await ReviewChecks.Live(ProductConfig.Resolve(reviewProduct), args[0] == "--capture");
    Console.WriteLine($"{args[0]} {reviewProduct} passed.");
    return;
}

if (args is ["--live-v32", var target])
{
    await ReviewChecks.LiveV32(target);
    Console.WriteLine($"--live-v32 {target} passed.");
    return;
}

if (args is ["--bridge-stations", var designed])
{
    await BridgeScopeChecks.Inspect(designed);
    return;
}
if (args is ["--bridge-scope", var scopeKind, var scopeOutput])
{
    await BridgeScopeChecks.Run(scopeKind, scopeOutput);
    return;
}

if (args is ["--tables", var tableProduct, var memberCount, var runCount, .. var tableOutput])
{
    await TableBenchmark.Run(ProductConfig.Resolve(tableProduct), int.Parse(memberCount), int.Parse(runCount), tableOutput.FirstOrDefault());
    return;
}

if (args is ["--benchmark-projection", "stream" or "materialize", var rowCountText])
{
    int n=int.Parse(rowCountText,System.Globalization.CultureInfo.InvariantCulture);
    if (n is <1 or >1000000) throw new ArgumentOutOfRangeException(nameof(size));
    var fields=Enumerable.Range(0,8).Select(i=>"Field"+i).ToList();
    var data=Enumerable.Range(0,n*fields.Count).Select(i=>(object?)(double)i).ToList();
    GC.Collect();
    long initial=GC.GetTotalMemory(true), allocated=GC.GetAllocatedBytesForCurrentThread();
    var clock=Stopwatch.StartNew();
    IReadOnlyList<Dictionary<string,object?>> rows=args[1]=="stream"
        ? CsiBridgeCom.ViewFromFlat(fields,data,n) : CsiBridgeCom.RowsFromFlat(fields,data,n);
    double sum=0;
    foreach(var row in rows) foreach(var value in row.Values) sum+=(double)value!;
    clock.Stop();
    long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
    long live=GC.GetTotalMemory(true)-initial;
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { mode=args[1], n, fields=fields.Count, sum,
        elapsed_ms=clock.Elapsed.TotalMilliseconds, allocated_bytes=bytes, live_bytes=live,
        peak_working_set=Process.GetCurrentProcess().PeakWorkingSet64 }));
    GC.KeepAlive(data);
    GC.KeepAlive(rows);
    return;
}

if (args is ["--sleep"])
{
    await Task.Delay(30000);
    return;
}

static void Check(bool ok, string scenario)
{
    if (!ok) throw new Exception(scenario);
}

var server = new McpServer("test", "1", new() { MaxResponseChars = 12000 });
int calls = 0;
server.AddTool(new()
{
    Name = "write",
    Description = "Fake mutation",
    InputSchema = SchemaBuilder.Object(),
    Handler = _ => Task.FromResult<object?>(new { sequence = ++calls, data = new string('x', 100000) })
});

async Task<JsonNode> Reply(string line) => JsonNode.Parse((await server.HandleLineAsync(line))!)!;
foreach (var line in new[]
{
    """{"jsonrpc":"2.0","id":1,"method":42}""",
    """{"jsonrpc":"2.0","id":{},"method":"ping"}""",
    """{"jsonrpc":"2.0","id":1}""",
    "null"
})
    Check((int)(await Reply(line))["error"]!["code"]! == -32600, line);

var invalid = await Reply("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"write","arguments":[]}}""");
Check((int)invalid["error"]!["code"]! == -32602 && calls == 0, "invalid arguments must not run a tool");
Check(await server.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") is null, "notification");
var ping = await Reply("""{"jsonrpc":"2.0","id":null,"method":"ping"}""");
Check(ping.AsObject().ContainsKey("id") && ping["result"] is JsonObject, "ping after malformed requests");

var temp = Directory.CreateTempSubdirectory("csix-tests-");
var spills = new HashSet<string>();
async Task<JsonNode> Write(string op)
{
    var reply = await Reply($$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"write","arguments":{"operation_id":"{{{op}}}"}} }""");
    var text = (string)reply["result"]!["content"]![0]!["text"]!;
    var body = JsonNode.Parse(text)!;
    if (body["full_output_path"] is JsonNode path) spills.Add((string)path!);
    Check(text.Length <= 12000, "oversized response or replay");
    return body;
}

try
{
    var a = await Write("a");
    var b = await Write("b");
    var replay = await Write("a");
    Check(calls == 2 && JsonNode.DeepEquals(a, replay["previous_result"]), "replay cached spill");
    Check(spills.Count == 2 && (int)JsonNode.Parse(File.ReadAllText((string)a["full_output_path"]!))!["sequence"]! == 1,
        "distinct spill files");

    var safety = new TargetSafety(temp.FullName);
    var model = Path.Combine(temp.FullName, "model.bdb");
    File.WriteAllText(model, "original");
    var first = safety.CopyCheckpoint(model, "repeat");
    File.WriteAllText(model, "changed");
    var second = safety.CopyCheckpoint(model, "repeat");
    Check(first.Id != second.Id && safety.ListCheckpoints(model).Count == 2 &&
        File.ReadAllText(first.CheckpointPath) == "original", "same-label checkpoints");
    safety.RecordChange("test", "one");
    safety.RecordChange("test", "two");
    safety.RecordChange("other", "skip");
    safety.RecordChange("test", "three");
    Check(safety.GetChangeRecords(2, "test").Select(r => r.Summary).SequenceEqual(["three", "two"]),
        "newest matching changes first");
    Check(safety.GetChangeRecords(0).Count == 0, "zero limit");
    using var ledger = new MemoryStream(Encoding.UTF8.GetBytes("\uFEFFfirst\r\n" + new string('橋', 12000) + "\n\nlast"));
    Check(TargetSafety.RecentLines(ledger).SequenceEqual(["last", new string('橋', 12000), "first"]), "UTF-8 reverse blocks");
    var writers = Enumerable.Range(0, 4).Select(_ => new TargetSafety(temp.FullName)).ToArray();
    Parallel.For(0, 80, i => writers[i % 4].RecordChange("parallel", i.ToString()));
    var audit = safety.VerifyLedgerIntegrity();
    Check((bool)audit["valid"]! && (int)audit["records_checked"]! == 86, "concurrent ledger chain");
    Console.WriteLine("Ledger checks passed.");

    await EngineeringChecks.Run(temp.FullName);
    BridgeEvidenceChecks.Run(temp.FullName);
    BridgeJobChecks.Run(temp.FullName);
    ComparisonChecks.Run();
    TableBenchmark.Offline(temp.FullName);
    ReviewChecks.Offline(temp.FullName);
    BridgeScopeChecks.Offline();
    await ReviewChecks.Discovery(temp.FullName);
    await BudgetChecks.Run();
    await TestDeadlines();
    await TestRequests();
    await TestPipe();
    await PluginRouting.Run(temp.FullName);
    if (args.Contains("--installed"))
    {
        foreach (var product in ProductConfig.All)
        {
            using var api = new CsiBridgeCom(product);
            Check(api.IsAvailable, product.Key + " installed");
            var version = await api.Sta.RunAsync(api.GetOapiVersion, TimeSpan.FromSeconds(15));
            var cold = new CsiDocs(api.InstallDir, product, temp.FullName).GetIndex();
            var warm = new CsiDocs(api.InstallDir, product, temp.FullName).GetIndex();
            Check(version > 0 && cold.Count > 0 && cold.Count == warm.Count, "installed API and docs");
            Console.WriteLine($"{product.Key} API {version}, fresh and cached docs {cold.Count}");
        }
    }
    Console.WriteLine("Regression checks passed.");
}
finally
{
    foreach (var path in spills) File.Delete(path);
    temp.Delete(recursive: true);
}

static async Task TestDeadlines()
{
    using var sta = new StaExecutor();
    using var gate = new ManualResetEventSlim();
    int writes = 0;
    var blocker = sta.RunAsync(() => gate.Wait(TimeSpan.FromSeconds(10)));
    try
    {
        await sta.RunAsync(() => ++writes, TimeSpan.FromMilliseconds(150));
        throw new Exception("queued call did not time out");
    }
    catch (TimeoutException) { }
    finally { gate.Set(); }
    await blocker;
    Check(await sta.RunAsync(() => writes) == 0, "expired queued work was skipped");
    try
    {
        await sta.RunAsync(() =>
        {
            StaExecutor.Token.WaitHandle.WaitOne(5000);
            StaExecutor.Token.ThrowIfCancellationRequested();
            return ++writes;
        }, TimeSpan.FromMilliseconds(200));
        throw new Exception("active call did not time out");
    }
    catch (TimeoutException) { }
    Check(await sta.RunAsync(() => ++writes) == 1, "STA recovered without a late write");
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--sleep")
        { UseShellExecute = false, CreateNoWindow = true })!;
    try
    {
        CsiDocs.WaitForExtraction(child, TimeSpan.FromMilliseconds(200), default);
        throw new Exception("extractor did not time out");
    }
    catch (TimeoutException) { Check(child.HasExited, "stalled extractor stopped"); }
    Console.WriteLine("Queued, active and extractor deadlines passed.");
}

static async Task TestRequests()
{
    var mcp = new McpServer("test", "1", new() { ToolTimeoutSeconds = 1 });
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int calls = 0;
    mcp.AddTool(new()
    {
        Name = "slow", Description = "test", InputSchema = SchemaBuilder.Object(),
        Handler = async _ =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            await Task.Delay(5000, StaExecutor.Token);
            return 1;
        }
    });
    const string request = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"slow","arguments":{"operation_id":"same"}}}""";
    var first = mcp.HandleLineAsync(request);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
    var others = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => mcp.HandleLineAsync(request))));
    Check(others.All(r => r!.Contains("DUPLICATE_OPERATION")), "concurrent duplicates");
    Check((await first)!.Contains("OPERATION_TIMEOUT"), "timeout response");
    var retry = await mcp.HandleLineAsync(request);
    for (int i = 0; i < 100 && retry!.Contains("DUPLICATE_OPERATION"); i++)
    {
        await Task.Delay(10);
        retry = await mcp.HandleLineAsync(request);
    }
    Check(calls == 1 && retry!.Contains("duplicate_operation") && retry.Contains("\"isError\":true"), "timeout replay");

    // Progress notifications, client cancellation, product-aware hints and MCP image blocks
    var notes = new List<string>();
    var cancelServer = new McpServer("csix-etabs", "1", new() { ToolTimeoutSeconds = 30, ProductDisplayName = "ETABS" });
    cancelServer.SetNotificationSink(n => { lock (notes) notes.Add(n); return Task.CompletedTask; });
    var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    cancelServer.AddTool(new()
    {
        Name = "long_read", Description = "test", ReadOnly = true, InputSchema = SchemaBuilder.Object(),
        Handler = async _ =>
        {
            await McpServer.ReportProgressAsync(1, 2, "halfway");
            running.TrySetResult();
            await Task.Delay(10000, StaExecutor.Token);
            return new { ok = true };
        }
    });
    cancelServer.AddTool(new()
    {
        Name = "img_tool", Description = "test", ReadOnly = true, InputSchema = SchemaBuilder.Object(),
        Handler = _ => Task.FromResult<object?>(new McpRichResult(new { ok = true }, [new McpImageContent("AAAA")]))
    });
    var inFlight = cancelServer.HandleLineAsync("""{"jsonrpc":"2.0","id":77,"method":"tools/call","params":{"name":"long_read","arguments":{},"_meta":{"progressToken":"tok-1"}}}""");
    await running.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check(await cancelServer.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":77}}""") is null, "cancel notification");
    var cancelReply = (await inFlight)!;
    Check(cancelReply.Contains("CANCELLED") && cancelReply.Contains("ETABS") && !cancelReply.Contains("CSiBridge"), "client cancellation and product hint");
    Check(notes.Any(n => n.Contains("notifications/progress") && n.Contains("tok-1") && n.Contains("halfway")), "progress notification delivered");
    var imgReply = JsonNode.Parse((await cancelServer.HandleLineAsync("""{"jsonrpc":"2.0","id":78,"method":"tools/call","params":{"name":"img_tool","arguments":{}}}"""))!)!;
    var imgContent = imgReply["result"]!["content"]!.AsArray();
    Check(imgContent.Count == 2 && (string?)imgContent[1]!["type"] == "image" && (string?)imgContent[1]!["data"] == "AAAA", "MCP image block");

    Console.WriteLine("Concurrent operation, progress, cancellation and image checks passed.");
}

static async Task TestPipe()
{
    var plugin = new PluginInstanceInfo { PipeName = "csix-test-" + Guid.NewGuid().ToString("N") };
    using var pipe = new NamedPipeServerStream(plugin.PipeName, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    using var com = new CsiBridgeCom();
    var pending = com.Sta.RunAsync(() => com.InvokeViaPluginPipe(plugin, "test", null), TimeSpan.FromSeconds(1));
    await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(5));
    using var reader = new StreamReader(pipe);
    Check((await reader.ReadLineAsync())!.Contains("test"), "pipe received request");
    try { await pending; throw new Exception("pipe did not time out"); }
    catch (TimeoutException) { }
    Check(await com.Sta.RunAsync(() => true).WaitAsync(TimeSpan.FromSeconds(3)), "STA released after pipe timeout");
    Console.WriteLine("Pipe timeout passed.");
}
