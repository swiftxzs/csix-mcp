using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CSiBridge.Mcp;

internal sealed class BridgeJob : IDisposable
{
    internal static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "csix", "bridge-jobs");
    internal readonly string Root;
    internal readonly string Id;
    readonly FileStream lease;
    readonly JsonObject data;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Dictionary<string,string> owned = new();
    internal int LastVerified { get; private set; }
    internal string Phase { get; private set; } = "snapshot";
    internal string Hint => $"Job {Id}, {Phase}, last verified batch {LastVerified}. Call get_bridge_design_job with this job_id. Check CSI activity before retrying.";
    internal sealed class Tracking { internal volatile BridgeJob? Job; }
    internal void GatewayExpired()
    {
        // The STA may still be inside a COM call. Never contend for its manifest writer.
        try { Atomic(Path.Combine(Root, "gateway-timeout.txt"), $"{DateTimeOffset.UtcNow:O} {Hint}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.Error.WriteLine($"Cannot persist timeout for {Id}: {ex.Message}"); }
    }
    internal static readonly AsyncLocal<Tracking?> Current = new();

    static void Check(bool ok, string message)
    {
        if (!ok) throw new CsiError(message, CsiErrorCode.RECOVERY_FAILED);
    }

    internal static void Plain(string path) => Check(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Linked job paths are unsupported.");
    static string Folder(string home, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var guid) || id != guid.ToString("N")) throw new ArgumentException("Invalid job_id");
        Plain(home);
        var dir = Path.Combine(home, id);
        Plain(dir);
        return dir;
    }

    internal BridgeJob(object evidence, BridgeBatches.Part[] plan, string? home = null, string? parent = null)
    {
        home ??= Home;
        Id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(home);
        Plain(home);
        Root = Directory.CreateDirectory(Path.Combine(home, Id)).FullName;
        Plain(Root);
        lease = new(Path.Combine(Root, "lease"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            data = JsonSerializer.SerializeToNode(new
            {
                schema_version = 1, job_id = Id, parent_job_id = parent, directory = Root, started_utc = DateTimeOffset.UtcNow,
                gateway_pid = Environment.ProcessId, evidence, coverage_verified = false,
                batches = plan.Select((part, i) => new { batch = i + 1, state = "pending", assignments = part.Demands,
                    combinations = part.Keep, model = $"batch-{i+1}/design.bdb", results = $"batch-{i+1}/results.json" })
            })!.AsObject();
            Save("preparing");
            if (Current.Value is { } tracking) tracking.Job = this;
        }
        catch { lease.Dispose(); throw; }
    }

    internal static void Space(long bytes, int batches, long free)
    {
        long estimate = checked(bytes * (1L + batches) + 64L * 1024 * 1024);
        Check(free >= estimate, $"Insufficient scratch space. Need at least {estimate} bytes, available {free}. Free space and retry.");
    }

    internal static void Atomic(string path, string text)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(System.Text.Encoding.UTF8.GetBytes(text));
                file.Flush(true);
            }
            // Windows may deny replacing a manifest while a status reader has it open.
            // Keep the last complete document visible throughout the retry window.
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(tmp, path, true); return; }
                catch (IOException e) when (attempt < 7 && (e.HResult & 0xffff) is 32 or 33)
                { Thread.Sleep(10 << attempt); }
                catch (UnauthorizedAccessException) when (attempt < 7 && File.Exists(path))
                { Thread.Sleep(10 << attempt); }
            }
        }
        finally
        {
            try { File.Delete(tmp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"Could not remove temporary manifest {tmp}: {e.Message}"); }
        }
    }

    // Normalize typed timestamps to JSON strings before hashing, including offset escaping.
    static string Digest(JsonObject obj) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(JsonNode.Parse(obj.ToJsonString()))));
    static void Write(string root, JsonObject obj)
    {
        obj.Remove("checksum");
        obj["checksum"] = Digest(obj);
        Atomic(Path.Combine(root, "job.json"), obj.ToJsonString());
    }
    JsonObject Batch(int i) => data["batches"]![i]!.AsObject();
    int index = -1;
    void Save(string state)
    {
        data["state"] = state;
        data["phase"] = Phase;
        data["updated_utc"] = DateTimeOffset.UtcNow;
        data["elapsed_seconds"] = clock.Elapsed.TotalSeconds;
        data["last_verified_batch"] = LastVerified;
        data["scratch"] = JsonSerializer.SerializeToNode(owned);
        Write(Root, data);
    }
    internal void Step(int i, string state, string phase, Process? process = null, object? verified = null)
    {
        index = i;
        Phase = phase;
        var row = Batch(i);
        row["state"] = state;
        row["updated_utc"] = DateTimeOffset.UtcNow;
        if (state == "preparing") row["started_utc"] = DateTimeOffset.UtcNow;
        if (process != null)
        {
            row["pid"] = process.Id;
            row["process_started_utc"] = process.StartTime.ToUniversalTime();
        }
        if (verified != null)
        {
            row["verified_utc"] = DateTimeOffset.UtcNow;
            row["verification"] = JsonSerializer.SerializeToNode(verified);
            LastVerified = i + 1;
        }
        Save(verified == null ? state : "verifying");
    }

    internal void Exited(int i, int code, double seconds)
    {
        Batch(i)["exit_code"] = code;
        Batch(i)["native_seconds"] = seconds;
        Batch(i)["exited_utc"] = DateTimeOffset.UtcNow;
        Save("running");
    }

    static bool Scratch(string relative) => Regex.IsMatch(relative,
        @"\A(?:source\.(?:BDB|MSH|K_[0-9A-Z]+|Y[0-9_$]*)|batch-(?:[1-9]|[1-5][0-9]|6[0-4])/design\.(?:BDB|MSH|K_[0-9A-Z]+|Y[0-9_$]*|\$br|bbk|ico))\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal void Record(string dir)
    {
        Plain(dir);
        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string relative = Path.GetRelativePath(Root, file).Replace('\\','/');
            if (!Scratch(relative)) continue;
            Plain(file);
            owned[relative] = BridgeEvidence.Hash(file);
        }
    }

    internal void Prepared(int i)
    {
        Batch(i)["state"] = "pending";
        Batch(i)["prepared_utc"] = DateTimeOffset.UtcNow;
        Save("preparing");
    }

    internal void Finalizing() { index = -1; Phase = "final source verification"; Save("verifying"); }

    internal void Complete()
    {
        Check(data["batches"]!.AsArray().All(b => (string?)b!["state"] == "verified" && b["verification"] != null), "Incomplete job");
        data["coverage_verified"] = true;
        Phase = "complete";
        Save("verified");
    }
    internal void Fail(Exception error, bool uncertain, bool cancelled)
    {
        string state = uncertain ? "timeout_unknown" : cancelled ? "cancelled" : "failed";
        if (index >= 0 && (string?)Batch(index)["state"] != "verified") Batch(index)["state"] = state;
        data["coverage_verified"] = false;
        data["failure"] = error.Message;
        data["failure_type"] = error.GetType().Name;
        data["recovery"] = Hint;
        Save(state);
    }

    public void Dispose() => lease.Dispose();

    static JsonObject Read(string root, string id)
    {
        var path = Path.Combine(root, "job.json");
        Plain(path);
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
        }
        if (JsonNode.Parse(bytes) is not JsonObject obj)
            throw new CsiError("Invalid job manifest", CsiErrorCode.RECOVERY_FAILED);
        var checksum = (string?)obj["checksum"];
        obj.Remove("checksum");
        Check(checksum == Digest(obj) && (int?)obj["schema_version"] == 1 && (string?)obj["job_id"] == id &&
            (string?)obj["directory"] == root, "Invalid job manifest. Preserve files for manual inspection.");
        return obj;
    }

    static FileStream Lock(string root)
    {
        var path = Path.Combine(root, "lease");
        Plain(path);
        return new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
    internal static JsonObject Get(string id, string? home = null)
    {
        string root = Folder(home ?? Home, id);
        var obj = Read(root, id);
        try
        {
            using var guard = Lock(root);
            obj = Read(root, id);
            obj["active"] = false;
            if ((string?)obj["state"] is "running" or "preparing" or "verifying")
            {
                obj["state"] = "timeout_unknown";
                obj["recovery"] = "Gateway interrupted. Check native processes before manual recovery.";
            }
        }
        catch (IOException)
        {
            obj["active"] = true;
            if (File.Exists(Path.Combine(root, "gateway-timeout.txt")) && (bool?)obj["coverage_verified"] != true)
            {
                obj["state"] = "timeout_unknown";
                obj["recovery"] = "Gateway expired. A worker may still be active. Inspect CSI before retrying.";
            }
        }
        return obj;
    }

    internal static JsonObject Inspect(string id)
    {
        var info = Get(id);
        info.Remove("scratch");
        var source = info["evidence"]!.AsObject();
        foreach (string key in new[] { "members", "demands", "cuts", "files" }) source.Remove(key);
        foreach (var item in info["batches"]!.AsArray())
        {
            var row = item!.AsObject();
            row.Remove("combinations");
            row.Remove("assignments");
            row["verification"]?.AsObject().Remove("assignments");
        }
        info["manifest"] = Path.Combine((string)info["directory"]!, "job.json");
        return info;
    }

    internal static FileStream Reserve()
    {
        Directory.CreateDirectory(Home);
        Plain(Home);
        try { return new(Path.Combine(Home, "design.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new CsiError("Another bridge design job is active or storage is unavailable."); }
    }

    internal static object Cancel(string id, string? home = null)
    {
        var obj = Get(id, home);
        Check((bool?)obj["active"] == true && (string?)obj["state"] is "running" or "preparing" or "verifying",
            "Only an active job may receive cancellation.");
        Atomic(Path.Combine(Folder(home ?? Home,id),"cancel.request"),DateTimeOffset.UtcNow.ToString("O"));
        return new { job_id = id, cancellation_requested = true, note = "Check status for confirmed termination." };
    }

    internal void Poll(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(Path.Combine(Root,"cancel.request"))) throw new OperationCanceledException("Job cancellation requested");
    }

    internal static void VerifySource(string id, string model, string? home = null)
    {
        var job = Get(id, home);
        var evidence = job["evidence"]!;
        Check((bool?)job["active"] == false && (string?)job["state"] is "failed" or "cancelled" or "verified" &&
            string.Equals(model, (string?)evidence["source_file"], StringComparison.OrdinalIgnoreCase),
            "Expected the saved source of a stopped bridge job.");
        BridgeEvidence.Verify(model, evidence["files"]!.Deserialize<BridgeEvidence.Stamp[]>()!);
    }

    internal static JsonObject Previous(string id, string? home = null)
    {
        var previous = Get(id,home);
        Check((bool?)previous["active"] == false && (string?)previous["state"] is "failed" or "cancelled" &&
            previous["cleaned_utc"] == null, "Resume requires an inactive failed or cancelled job with retained files.");
        return previous;
    }

    internal static int Reusable(JsonObject previous, object evidence, BridgeBatches.Part[] plan)
    {
        Check(JsonNode.DeepEquals(previous["evidence"],JsonSerializer.SerializeToNode(evidence)),
            "Source, build or approved inputs changed. Start a new job.");
        var batches = previous["batches"]!.AsArray();
        int verified = (int)previous["last_verified_batch"]!;
        Check(batches.Count == plan.Length && verified >= 0 && verified <= plan.Length,"Invalid prior plan");
        for (int i=0;i<plan.Length;i++)
        {
            var item = batches[i]!;
            Check(item["assignments"]!.Deserialize<BridgeBatches.Demand[]>()!.SequenceEqual(plan[i].Demands) &&
                plan[i].Keep.SetEquals(item["combinations"]!.Deserialize<string[]>()!), "Partition membership changed");
            if (i < verified)
                Check((string?)item["state"] == "verified" && item["verification"]?["results_sha256"] != null,
                    "Retained batch has no verified result fingerprint. Start a new job.");
        }
        return verified;
    }

    internal Dictionary<string,object?> Reuse(JsonObject previous, int i, string model)
    {
        string prior = (string)previous["directory"]!;
        string dir = Path.Combine(prior,$"batch-{i+1}");
        Plain(dir);
        string oldModel = Path.Combine(dir,"design.bdb"), oldJson = Path.Combine(dir,"results.json");
        Plain(oldModel);
        Plain(oldJson);
        var verified = previous["batches"]![i]!["verification"]!;
        var dest = Directory.CreateDirectory(Path.GetDirectoryName(model)!).FullName;
        Plain(dest);
        string result = Path.Combine(dest,"results.json");
        var expected = previous["scratch"]!.AsObject().Where(p => p.Key.StartsWith($"batch-{i+1}/",StringComparison.Ordinal)).ToArray();
        foreach (var (name,hash) in expected)
        {
            Check(Scratch(name),"Invalid retained path");
            var path = Path.Combine(prior,name);
            Plain(path);
            var target = Path.Combine(Root,name);
            File.Copy(path,target);
            Check(BridgeEvidence.Hash(target) == (string?)hash,"Modified retained model or analysis");
        }
        File.Copy(oldJson,result);
        Check(BridgeEvidence.Hash(model) == (string?)verified["output_sha256"] &&
            BridgeEvidence.Hash(result) == (string?)verified["results_sha256"], "Retained output changed");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(result));
        Check(doc.RootElement.GetProperty("schema_version").GetInt32() == 2,"Unsupported result schema");
        var row = verified.Deserialize<Dictionary<string,object?>>()!;
        row["model"] = model;
        row["reused_from"] = (string?)previous["job_id"];
        row["seconds"] = 0d;
        Record(dest);
        Step(i,"verified",$"reused batch {i+1}",verified:row);
        return row;
    }

    internal static object List()
    {
        var jobs = new List<object>();
        if (!Directory.Exists(Home)) return jobs;
        Plain(Home);
        foreach (var dir in new DirectoryInfo(Home).EnumerateDirectories().OrderByDescending(d => d.CreationTimeUtc))
        {
            if (!Guid.TryParseExact(dir.Name, "N", out _)) continue;
            try
            {
                var o = Get(dir.Name);
                jobs.Add(new { job_id = dir.Name, state = o["state"], active = o["active"], updated_utc = o["updated_utc"],
                    last_verified_batch = o["last_verified_batch"], cleaned_utc = o["cleaned_utc"] });
            }
            catch (Exception) { jobs.Add(new { job_id = dir.Name, state = "unreadable" }); }
        }
        return jobs;
    }

    static FileStream CleanupLock(string root)
    {
        try { return Lock(root); }
        catch (IOException) { throw new CsiError("Active or missing job lease. Cleanup blocked.", CsiErrorCode.RECOVERY_FAILED); }
    }

    // Hold the parent lease only while copying its verified prefix. Recheck after
    // acquisition in case cleanup ran between preflight and the background worker.
    internal static FileStream ProtectReuse(JsonObject previous, string? home = null)
    {
        string id = (string)previous["job_id"]!;
        string root = Folder(home ?? Home, id);
        var guard = CleanupLock(root);
        try
        {
            var current = Read(root, id);
            current["active"] = false;
            Check(current["cleaned_utc"] == null && JsonNode.DeepEquals(current, previous),
                "Retained job changed before reuse.");
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    internal static object Cleanup(string id, string? home = null)
    {
        var root = Folder(home ?? Home, id);
        using var guard = CleanupLock(root);
        var o = Read(root, id);
        Check((string?)o["state"] is "verified" or "failed" or "cancelled", "Uncertain job activity. Cleanup blocked.");
        var remove = new List<string>();
        foreach (var (name, hash) in o["scratch"]!.AsObject())
        {
            Check(Scratch(name), "Unexpected scratch path");
            string path = Path.Combine(root, name);
            Plain(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) continue;
            Plain(path);
            Check(BridgeEvidence.Hash(path) == (string?)hash, $"Changed scratch file {name}. Cleanup blocked.");
            remove.Add(path);
        }
        foreach (var path in remove) File.Delete(path);
        o["cleaned_utc"] = DateTimeOffset.UtcNow;
        Write(root, o);
        return new { job_id = id, removed_files = remove.Count, retained = "job.json, logs, summary and results" };
    }
}
