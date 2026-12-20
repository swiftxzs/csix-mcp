using CSiBridge.Mcp;

internal static class BridgeJobChecks
{
    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is CsiError or IOException or ArgumentException or System.Text.Json.JsonException) { return; }
        throw new Exception("Unsafe operation allowed");
    }

    internal static void Run(string temp)
    {
        var home = Path.Combine(temp, "jobs");
        BridgeBatches.Part part = new([new("req","set","combo")], new() { "combo" });
        BridgeJob Create() => new(new { source_file = "fixture.bdb" }, [part, part], home);
        try
        {
            BridgeBatches.StartWorker(() => throw new CsiError("license denied"));
            throw new Exception("Expected startup failure");
        }
        catch (CsiError e) when (e.Message.Contains("license denied") && e.Message.Contains("startup")) { }
        Reject(() => BridgeBatches.StartNative(new(Path.Combine(temp, "missing.exe")) { UseShellExecute = false }));
        Reject(() => BridgeJob.Space(100, 2, 299));
        Reject(() => BridgeJob.Cleanup("../outside", home));
        foreach (var phase in new[] { "preparing", "running", "verifying" })
        {
            using var job = Create();
            job.Step(0, "verified", "verified", verified: new { rows = 24 });
            job.Step(1, phase, phase);
            Reject(job.Complete);
            Reject(() => BridgeJob.Cleanup(job.Id, home));
            if ((bool?)BridgeJob.Get(job.Id, home)["active"] != true) throw new Exception("Live lease not detected");
            BridgeJob.Cancel(job.Id,home);
            try { job.Poll(default); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { }
            job.GatewayExpired();
            if ((string?)BridgeJob.Get(job.Id, home)["state"] != "timeout_unknown")
                throw new Exception("Uncertain worker after timeout");
            job.Fail(new OperationCanceledException(), phase != "running", true);
            job.Dispose();
            var result = BridgeJob.Get(job.Id, home);
            if ((int?)result["last_verified_batch"] != 1 || (bool?)result["coverage_verified"] != false ||
                (string?)result["state"] != (phase == "running" ? "cancelled" : "timeout_unknown"))
                throw new Exception("Interrupted job reported incorrectly");
            if (phase != "running") Reject(() => BridgeJob.Cleanup(job.Id, home));
        }
        using var stopped = Create();
        string batch = Directory.CreateDirectory(Path.Combine(stopped.Root,"batch-1")).FullName;
        string model = Path.Combine(batch,"design.bdb"), results = Path.Combine(batch,"results.json");
        File.WriteAllText(model,"unchanged");
        File.WriteAllText(results,"""{"schema_version":2}""");
        stopped.Record(batch);
        stopped.Step(0,"verified","verified",verified:new { output_sha256=BridgeEvidence.Hash(model),results_sha256=BridgeEvidence.Hash(results) });
        stopped.Step(1,"running","second");
        stopped.Fail(new OperationCanceledException(),false,true);
        stopped.Dispose();
        var previous = BridgeJob.Previous(stopped.Id,home);
        if (BridgeJob.Reusable(previous,new { source_file="fixture.bdb" },[part,part])!=1) throw new Exception("Bad resume prefix");
        Reject(() => BridgeJob.Reusable(previous,new { source_file="changed" },[part,part]));
        using var next=Create();
        next.Reuse(previous,0,Path.Combine(next.Root,"batch-1","design.bdb"));
        if (next.LastVerified != 1) throw new Exception("No verified evidence reused");
        File.WriteAllText(results,"changed");
        using var bad=Create();
        Reject(() => bad.Reuse(previous,0,Path.Combine(bad.Root,"batch-1","design.bdb")));
        using var crashed = Create();
        crashed.Dispose();
        if ((string?)BridgeJob.Get(crashed.Id, home)["state"] != "timeout_unknown") throw new Exception("Lost gateway");
        Reject(() => BridgeJob.Cleanup(crashed.Id, home));
        using var done = Create();
        string own = Path.Combine(done.Root, "source.BDB"), other = Path.Combine(done.Root, "notes.txt");
        File.WriteAllText(own, "model");
        File.WriteAllText(other, "keep");
        done.Record(done.Root);
        for (int i = 0; i < 2; i++) done.Step(i, "verified", "verified", verified: new { rows = 24 });
        done.Complete();
        done.Dispose();
        File.WriteAllText(own, "different");
        Reject(() => BridgeJob.Cleanup(done.Id, home));
        File.WriteAllText(own, "model");
        BridgeJob.Cleanup(done.Id, home);
        if (File.Exists(own) || !File.Exists(other)) throw new Exception("Cleanup scope");
        File.WriteAllText(Path.Combine(done.Root, "job.json"), "{}");
        Reject(() => BridgeJob.Cleanup(done.Id, home));
        Console.WriteLine("Job interruption, manifest and cleanup checks passed.");
    }
}
