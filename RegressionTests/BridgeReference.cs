using CSiBridge.Mcp;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class BridgeReference
{
    internal static async Task Small(string id, int size, bool reverse)
    {
        var job = BridgeJob.Get(id);
        if ((bool?)job["coverage_verified"] != true || (bool?)job["active"] != false || job["cleaned_utc"] != null)
            throw new Exception("Use an inactive verified fixture");
        var source = job["evidence"]!;
        var stamps = source["files"]!.Deserialize<BridgeEvidence.Stamp[]>()!;
        var identity = source["identity"]!.Deserialize<BridgeEvidence.Identity>()!;
        var demands = source["demands"]!.Deserialize<BridgeBatches.Demand[]>()!;
        var members = source["members"]!.Deserialize<BridgeBatches.Member[]>()!;
        if (size is not (1 or 2 or 4 or 8)) throw new ArgumentException("Use size 1, 2, 4 or 8");
        var selected = demands.GroupBy(x => x.Request).SelectMany(group => group.Take(size+1)).ToArray();
        var parts = BridgeBatches.Plan(selected, members, size);
        if (parts.Length < 2) throw new ArgumentException("Fixture too small for a split");
        var keep = parts.SelectMany(p => p.Keep).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string dir = Directory.CreateTempSubdirectory("csix-small-").FullName;
        string model = Path.Combine(dir, "test.bdb");
        BridgeEvidence.Copy(Path.Combine((string)job["directory"]!, "source.BDB"), model, stamps);
        using var c = new CsiBridgeCom(ProductConfig.CSiBridge);
        string referenceJob;
        try
        {
            await c.Sta.RunAsync(() =>
            {
                c.Connect("start",visible:false);
                c.Checked("File.OpenFile",new object[]{model});
                if (!string.Equals(c.ModelFile(),model,StringComparison.OrdinalIgnoreCase)) throw new Exception("Wrong model");
                BridgeEvidence.CheckIdentity(identity, BridgeEvidence.Read(c));
                foreach (var d in demands.Except(selected))
                    c.Checked("BridgeDesign.Request.Superstructure.DeleteDemand", new object[]{d.Request,d.Set});
                foreach (var combo in Engineering.Names(c,"RespCombo.GetNameList").Where(x => !keep.Contains(x)))
                    c.Checked("RespCombo.Delete",new object[]{combo});
                c.Checked("File.Save",new object[]{""});
                c.Checked("Analyze.RunAnalysis");
                c.Checked("File.Save",new object[]{""});
                c.AnalyzedRevision = c.ModelRevision;
                c.SavedAnalysis = new(model,BridgeEvidence.Inventory(model));
                return true;
            });
            var report = (Dictionary<string,object?>)(await BridgeBatches.Run(c,identity.Bridge,300,size,reverse))!;
            referenceJob = (string)report["job_id"]!;
            Console.WriteLine($"Fixture {id} split {size} reverse {reverse} job {referenceJob}");
        }
        finally { await c.Sta.RunAsync(() => { if (c.IsConnected) c.Disconnect(true); return true; }); }
        string folder = await Run(referenceJob, 360);
        BridgeComparison.Run(referenceJob,folder,Path.Combine(folder,"diagnostics"));
    }

    internal static async Task<string> Run(string id, int seconds)
    {
        if (seconds is < 1 or > 3600) throw new ArgumentException("Invalid native timeout");
        var job = BridgeJob.Get(id);
        if ((bool?)job["coverage_verified"] != true || (bool?)job["active"] != false || job["cleaned_utc"] != null)
            throw new Exception("Use an inactive verified job with retained files");
        string root = (string)job["directory"]!;
        var source = job["evidence"]!;
        var stamps = source["files"]!.Deserialize<BridgeEvidence.Stamp[]>()!;
        var identity = source["identity"]!.Deserialize<BridgeEvidence.Identity>()!;
        var types = source["types"]!.Deserialize<Dictionary<string,string>>()!;
        var cuts = source["cuts"]!.Deserialize<HashSet<BridgeBatches.Cut>>()!;
        string dir = Directory.CreateTempSubdirectory("csix-uninterrupted-").FullName;
        string model = Path.Combine(dir, "design.bdb");
        Console.WriteLine($"Reference {id} {dir}");
        BridgeEvidence.Copy(Path.Combine(root, "source.BDB"), model, stamps);
        using var c = new CsiBridgeCom(ProductConfig.CSiBridge);
        var exe = Path.Combine(c.InstallDir,"CSiBridge.exe");
        var before = File.GetLastWriteTimeUtc(model);
        var watch = Stopwatch.StartNew();
        string state = "unverified";
        try
        {
            using var proc = BridgeBatches.StartNative(new(exe) { UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden, ArgumentList = { model, "/B", "P", "/C" } });
            if (!proc.WaitForExit(seconds*1000))
            {
                proc.Kill(true);
                proc.WaitForExit(10000);
                throw new TimeoutException("Uninterrupted reference timed out");
            }
            watch.Stop();
            if (proc.ExitCode != 0) throw new Exception($"Native exit {proc.ExitCode}");
            BridgeEvidence.CheckOutput(model, before, stamps);
            await c.Sta.RunAsync(() =>
            {
                try
                {
                    c.Connect("start", programPath:exe, visible:false);
                    c.Checked("File.OpenFile",new object[]{model});
                    if (!string.Equals(c.ModelFile(), model, StringComparison.OrdinalIgnoreCase)) throw new Exception("Wrong reference model");
                    BridgeEvidence.CheckIdentity(identity, BridgeEvidence.Read(c));
                    BridgeBatches.ValidateInputs(c, identity.Bridge, types.Keys.ToArray(),
                        source["demands"]!.Deserialize<BridgeBatches.Demand[]>()!,
                        source["members"]!.Deserialize<BridgeBatches.Member[]>()!, cuts);
                    BridgeBatches.Results(c, identity.Bridge, types, cuts, dir, new { source, reference = id });
                    return true;
                }
                finally { if (c.IsConnected) c.Disconnect(true); }
            });
            state = "available";
            return dir;
        }
        finally
        {
            BridgeJob.Atomic(Path.Combine(dir,"reference.json"),JsonSerializer.Serialize(new
            {
                schema_version = 1, job_id = id, state, elapsed_seconds = watch.Elapsed.TotalSeconds,
                timeout_seconds = seconds, identity, files = stamps,
                results_sha256 = state == "available" ? BridgeEvidence.Hash(Path.Combine(dir,"results.json")) : null, combinations = source["members"]!.AsArray().Count
            }));
            Console.WriteLine($"{state} {watch.Elapsed.TotalSeconds:F1}s");
        }
    }
}
