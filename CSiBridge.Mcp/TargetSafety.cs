using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CSiBridge.Mcp;

public sealed class TargetPin
{
    public int? Pid { get; set; }
    public string? ModelPath { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public bool VerifiedForWrite { get; set; }
}

public sealed class CheckpointMeta
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string SourceModel { get; set; } = "";
    public string CheckpointPath { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public long SizeBytes { get; set; }
}

public sealed class ChangeRecord
{
    public string Id { get; set; } = "";
    public DateTimeOffset TimestampUtc { get; set; }
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? ModelFile { get; set; }
    public List<string> AffectedObjects { get; set; } = [];
    public string? Details { get; set; }
    public int HashVersion { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class TaskReportRecord
{
    public string TaskId { get; set; } = "";
    public string Outcome { get; set; } = "completed";
    public string Summary { get; set; } = "";
    public string Body { get; set; } = "";
    public string? ModelFile { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string ReportPath { get; set; } = "";
}

/// <summary>
/// rvt-mcp-style local safety layer: multi-instance discovery, PID/model pinning,
/// local .bdb checkpoints, JSONL change ledger, and Markdown task reports.
/// </summary>
public sealed class TargetSafety
{
    private readonly string _dataDir;
    private readonly string _changesPath;
    private readonly string _reportsDir;
    private readonly string _defaultCheckpointsDir;
    private readonly object _lock = new();

    public TargetPin Pin { get; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions CompactJsonOpts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public TargetSafety() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "csibridge-mcp-cs"))
    {
    }

    internal TargetSafety(string dataDir)
    {
        _dataDir = dataDir;
        _changesPath = Path.Combine(_dataDir, "changes.jsonl");
        _reportsDir = Path.Combine(_dataDir, "reports");
        _defaultCheckpointsDir = Path.Combine(_dataDir, "checkpoints");
    }

    public static List<Dictionary<string, object?>> ListAvailableTargets()
    {
        var results = new List<Dictionary<string, object?>>();
        foreach (var cfg in ProductConfig.All)
        {
            foreach (var proc in Process.GetProcessesByName(cfg.ProcessName))
            {
                try
                {
                    string? startUtc = null;
                    string? exe = null;
                    try { startUtc = proc.StartTime.ToUniversalTime().ToString("O"); } catch { }
                    try { exe = proc.MainModule?.FileName; } catch { }

                    results.Add(new Dictionary<string, object?>
                    {
                        ["product"] = cfg.DisplayName,
                        ["target_id"] = $"{cfg.Key}-{proc.Id}",
                        ["pid"] = proc.Id,
                        ["window_title"] = proc.MainWindowTitle,
                        ["start_time_utc"] = startUtc,
                        ["executable"] = exe
                    });
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        return results;
    }

    public Dictionary<string, object?> SwitchTarget(CsiBridgeCom com, int? pid, string? expectedModel, bool verify = true, bool rebind = false)
    {
        if (Pin.VerifiedAtUtc.HasValue && !rebind)
        {
            if (pid.HasValue && Pin.Pid.HasValue && pid != Pin.Pid)
                throw new CsiError("Explicit rebind required to change PID", CsiErrorCode.MODEL_CHANGED);
            pid ??= Pin.Pid;
        }

        bool enforcePin = Pin.VerifiedAtUtc.HasValue && !rebind;
        // An interrupted attach can leave a partially connected model. Block writes
        // until this switch or a subsequent explicit verification succeeds.
        Pin.VerifiedForWrite = false;
        Dictionary<string, object?> status;
        try { status = com.Connect("attach", pid: pid); }
        catch
        {
            Pin.VerifiedAtUtc ??= DateTimeOffset.UtcNow;
            throw;
        }
        var currentModel = status.GetValueOrDefault("model_file")?.ToString();
        if ((!string.IsNullOrWhiteSpace(expectedModel) &&
             !string.Equals(currentModel, expectedModel, StringComparison.OrdinalIgnoreCase)) ||
            (enforcePin && !MatchesPin(currentModel, status.GetValueOrDefault("pid") as int?)))
        {
            Pin.VerifiedAtUtc ??= DateTimeOffset.UtcNow;
            com.Disconnect(false);
            throw new CsiError("Active model or PID does not match the requested target", CsiErrorCode.MODEL_CHANGED);
        }

        UpdatePinFromStatus(status, pid);
        Pin.VerifiedForWrite = verify;
        return new Dictionary<string, object?>
        {
            ["target_id"] = Pin.Pid.HasValue ? $"{com.ProductCfg.Key}-{Pin.Pid.Value}" : $"{com.ProductCfg.Key}-active",
            ["pid"] = Pin.Pid,
            ["pinned_model"] = currentModel,
            ["verified_for_write"] = verify,
            ["status"] = status
        };
    }

    internal bool MatchesPin(string? currentModel, int? pid) =>
        (!Pin.Pid.HasValue || pid == Pin.Pid) &&
        string.Equals(currentModel, Pin.ModelPath, StringComparison.OrdinalIgnoreCase);

    internal void RequireWriteTarget(string? currentModel, int? pid)
    {
        if (Pin.VerifiedAtUtc == null) return;
        if (!Pin.VerifiedForWrite)
            throw new CsiError("Verify the selected target with switch_target before editing.", CsiErrorCode.PERMISSION_DENIED);
        if (!MatchesPin(currentModel, pid))
            throw new CsiError("Pinned model or PID changed", CsiErrorCode.MODEL_CHANGED);
    }

    public Dictionary<string, object?> GetCurrentTarget(CsiBridgeCom com)
    {
        var status = com.Status();
        var currentModel = status.GetValueOrDefault("model_file")?.ToString();
        bool matches = status["connected"] is true && Pin.VerifiedAtUtc.HasValue &&
            MatchesPin(currentModel, status.GetValueOrDefault("pid") as int?);
        return new Dictionary<string, object?>
        {
            ["connected"] = status["connected"],
            ["pinned_pid"] = Pin.Pid,
            ["pinned_model"] = Pin.ModelPath,
            ["active_model"] = currentModel,
            ["model_matches_pin"] = matches,
            ["verified_for_write"] = matches && Pin.VerifiedForWrite,
            ["verified_at_utc"] = Pin.VerifiedAtUtc?.ToString("O")
        };
    }

    public void UpdatePinFromStatus(Dictionary<string, object?> status, int? pid = null)
    {
        Pin.Pid = pid ?? status.GetValueOrDefault("pid") as int?;
        Pin.ModelPath = status.GetValueOrDefault("model_file")?.ToString();
        Pin.VerifiedAtUtc = DateTimeOffset.UtcNow;
        Pin.VerifiedForWrite = true;
    }

    public CheckpointMeta SaveCheckpoint(CsiBridgeCom com, string label = "checkpoint", bool saveCurrentFirst = true)
    {
        var status = com.Status();
        if (status["connected"] is not true)
            throw new CsiError("Not connected to CSiBridge : call connect first");

        var modelFile = status.GetValueOrDefault("model_file")?.ToString();
        RequireWriteTarget(modelFile, status.GetValueOrDefault("pid") as int?);
        if (string.IsNullOrWhiteSpace(modelFile))
            throw new CsiError("Current model has not been saved to disk yet; call save_model first before creating a checkpoint");

        if (saveCurrentFirst)
            com.Checked("File.Save", new Dictionary<string, object?> { ["FileName"] = modelFile });

        if (!File.Exists(modelFile))
            throw new CsiError($"Model file does not exist on disk: {modelFile}");

        return CopyCheckpoint(modelFile, label);
    }

    internal CheckpointMeta CopyCheckpoint(string modelFile, string label)
    {
        var modelDir = Path.GetDirectoryName(modelFile);
        var cpDir = !string.IsNullOrEmpty(modelDir)
            ? Path.Combine(modelDir, ".csibridge-mcp-checkpoints")
            : _defaultCheckpointsDir;
        Directory.CreateDirectory(cpDir);

        var safeLabel = new string(label.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (safeLabel.Length > 40) safeLabel = safeLabel[..40];
        if (string.IsNullOrEmpty(safeLabel)) safeLabel = "checkpoint";

        var id = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{safeLabel}_{Guid.NewGuid():N}";
        var ext = Path.GetExtension(modelFile);
        if (string.IsNullOrEmpty(ext)) ext = ".bdb";
        var cpFile = Path.Combine(cpDir, id + ext);
        File.Copy(modelFile, cpFile, overwrite: false);

        var meta = new CheckpointMeta
        {
            Id = id,
            Label = label,
            SourceModel = modelFile,
            CheckpointPath = cpFile,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            SizeBytes = new FileInfo(cpFile).Length
        };

        File.WriteAllText(Path.Combine(cpDir, id + ".json"), JsonSerializer.Serialize(meta, JsonOpts));
        RecordChange("checkpoint", $"Saved checkpoint '{id}' for {Path.GetFileName(modelFile)}", modelFile, [modelFile], cpFile);
        return meta;
    }

    public List<CheckpointMeta> ListCheckpoints(string? modelFile = null)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _defaultCheckpointsDir };
        if (!string.IsNullOrWhiteSpace(modelFile))
        {
            var d = Path.GetDirectoryName(modelFile);
            if (!string.IsNullOrEmpty(d))
                dirs.Add(Path.Combine(d, ".csibridge-mcp-checkpoints"));
        }

        var list = new List<CheckpointMeta>();
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var jf in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    var m = JsonSerializer.Deserialize<CheckpointMeta>(File.ReadAllText(jf), JsonOpts);
                    if (m is not null && File.Exists(m.CheckpointPath) &&
                        (string.IsNullOrWhiteSpace(modelFile) || string.Equals(modelFile, m.SourceModel, StringComparison.OrdinalIgnoreCase)) &&
                        Path.GetFileNameWithoutExtension(jf) == m.Id &&
                        string.Equals(Path.ChangeExtension(jf, Path.GetExtension(m.SourceModel)), m.CheckpointPath, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(jf, m.CheckpointPath, StringComparison.OrdinalIgnoreCase))
                        list.Add(m);
                }
                catch { }
            }
        }
        return list.OrderByDescending(x => x.CreatedAtUtc).ToList();
    }

    public Dictionary<string, object?> RestoreCheckpoint(CsiBridgeCom com, string checkpointId, string? modelFile = null)
    {
        var hit = ListCheckpoints(modelFile).FirstOrDefault(c => c.Id.Equals(checkpointId, StringComparison.OrdinalIgnoreCase))
            ?? throw new CsiError($"Checkpoint '{checkpointId}' not found");

        com.Checked("File.OpenFile", new Dictionary<string, object?> { ["FileName"] = hit.CheckpointPath });
        com.BumpModelRevision();
        if (!string.Equals(com.Status().GetValueOrDefault("model_file")?.ToString(), hit.CheckpointPath, StringComparison.OrdinalIgnoreCase))
            throw new CsiError("Could not verify restored path", CsiErrorCode.RECOVERY_FAILED);
        RecordChange("checkpoint_restore", $"Restored checkpoint '{hit.Id}'", hit.CheckpointPath, [hit.SourceModel], hit.CheckpointPath);
        return new Dictionary<string, object?>
        {
            ["restored"] = hit,
            ["note"] = "Checkpoint opened directly. Call save_model with the original path if you want to overwrite the working model.",
            ["status"] = com.Status()
        };
    }

    public bool DeleteCheckpoint(string checkpointId, string? modelFile = null)
    {
        var hit = ListCheckpoints(modelFile).FirstOrDefault(c => c.Id.Equals(checkpointId, StringComparison.OrdinalIgnoreCase));
        if (hit is null) return false;
        if (File.Exists(hit.CheckpointPath)) File.Delete(hit.CheckpointPath);
        var metaFile = Path.ChangeExtension(hit.CheckpointPath, ".json");
        if (File.Exists(metaFile)) File.Delete(metaFile);
        return true;
    }

    // Scan from EOF in blocks. Split on LF bytes before decoding so UTF-8 characters
    // and records crossing block boundaries survive intact. No stale sidecar index.
    internal static IEnumerable<string> RecentLines(Stream stream)
    {
        var block = new byte[8192];
        long position = stream.Length;
        using var reversed = new MemoryStream();
        while (position > 0)
        {
            int size = (int)Math.Min(block.Length, position);
            position -= size;
            stream.Position = position;
            stream.ReadExactly(block.AsSpan(0, size));
            for (int i = size - 1; i >= 0; i--)
            {
                if (block[i] != '\n') reversed.WriteByte(block[i]);
                if (block[i] != '\n' && position + i != 0) continue;
                if (reversed.Length == 0) continue;
                var bytes = reversed.GetBuffer();
                int count = (int)reversed.Length;
                Array.Reverse(bytes, 0, count);
                var line = Encoding.UTF8.GetString(bytes, 0, count).TrimStart('\uFEFF').TrimEnd('\r');
                reversed.SetLength(0);
                if (!string.IsNullOrWhiteSpace(line)) yield return line;
            }
        }
    }

    private IEnumerable<string> RecentLedgerLines()
    {
        using var stream = File.Open(_changesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        foreach (var line in RecentLines(stream)) yield return line;
    }

    public ChangeRecord RecordChange(string category, string summary, string? modelFile = null, List<string>? affected = null, string? details = null)
    {
        var rec = new ChangeRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            TimestampUtc = DateTimeOffset.UtcNow,
            Category = category,
            Summary = summary,
            ModelFile = modelFile,
            AffectedObjects = affected ?? [],
            Details = details
        };

        lock (_lock)
        {
            Directory.CreateDirectory(_dataDir);
            // All three product gateways share this ledger. Serialize tail lookup and append.
            using var mutex = new Mutex(false, @"Local\csix-ledger-" +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(_changesPath).ToUpperInvariant()))));
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException("Ledger is busy.");
            }
            catch (AbandonedMutexException) { /* ownership transferred to this writer */ }
            try { AppendRecord(rec); }
            finally { mutex.ReleaseMutex(); }
        }
        return rec;
    }

    private static string Canonical(ChangeRecord rec) => rec.HashVersion switch
    {
        0 => $"{rec.PrevHash}|{rec.Id}|{rec.TimestampUtc:O}|{rec.Category}|{rec.Summary}|{rec.ModelFile}",
        2 => JsonSerializer.Serialize(new { rec.HashVersion, rec.PrevHash, rec.Id, rec.TimestampUtc,
            rec.Category, rec.Summary, rec.ModelFile, rec.AffectedObjects, rec.Details }),
        _ => throw new InvalidDataException("Unsupported ledger format")
    };

    private void AppendRecord(ChangeRecord rec)
    {
        using var ledger = File.Open(_changesPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        rec.HashVersion = 2;
        rec.PrevHash = "GENESIS";
        if (RecentLines(ledger).FirstOrDefault() is string lastLine)
        {
            var previous = JsonSerializer.Deserialize<ChangeRecord>(lastLine, CompactJsonOpts);
            if (!string.IsNullOrEmpty(previous?.Hash)) rec.PrevHash = previous.Hash;
        }
        var canonical = Canonical(rec);
        rec.Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        if (ledger.Length > 0)
        {
            ledger.Seek(-1, SeekOrigin.End);
            if (ledger.ReadByte() != '\n') ledger.WriteByte((byte)'\n');
        }
        ledger.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rec, CompactJsonOpts) + Environment.NewLine));
    }

    public List<ChangeRecord> GetChangeRecords(int limit = 50, string? category = null)
    {
        lock (_lock)
        {
            if (limit <= 0 || !File.Exists(_changesPath))
                return [];

            var recent = new List<ChangeRecord>();
            foreach (var line in RecentLedgerLines())
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var rec = JsonSerializer.Deserialize<ChangeRecord>(line, CompactJsonOpts);
                    if (rec is null) continue;
                    if (!string.IsNullOrWhiteSpace(category) && !rec.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
                        continue;
                    recent.Add(rec);
                    if (recent.Count == limit) break;
                }
                catch { }
            }
            return recent;
        }
    }

    public Dictionary<string, object?> VerifyLedgerIntegrity()
    {
        lock (_lock)
        {
            if (!File.Exists(_changesPath))
                return new() { ["valid"] = true, ["records_checked"] = 0, ["note"] = "No change ledger file exists yet." };

            int checkedCount = 0;
            string expectedPrev = "GENESIS";
            var errors = new List<string>();

            foreach (var line in File.ReadLines(_changesPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                checkedCount++;
                try
                {
                    var rec = JsonSerializer.Deserialize<ChangeRecord>(line, CompactJsonOpts);
                    if (rec is null) { errors.Add($"Line {checkedCount}: null record"); continue; }
                    if (string.IsNullOrEmpty(rec.Hash))
                    {
                        if (rec.HashVersion != 0 || expectedPrev != "GENESIS") errors.Add($"Line {checkedCount}: missing hash");
                        continue;
                    }
                    if (!string.Equals(rec.PrevHash, expectedPrev, StringComparison.Ordinal))
                        errors.Add($"Line {checkedCount} ({rec.Id}): prev_hash mismatch");
                    var canonical = Canonical(rec);
                    var computed = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
                    if (!string.Equals(rec.Hash, computed, StringComparison.Ordinal))
                        errors.Add($"Line {checkedCount} ({rec.Id}): SHA-256 hash mismatch");
                    expectedPrev = rec.Hash;
                }
                catch (Exception ex)
                {
                    errors.Add($"Line {checkedCount}: parse error ({ex.Message})");
                }
            }

            return new Dictionary<string, object?>
            {
                ["valid"] = errors.Count == 0,
                ["records_checked"] = checkedCount,
                ["errors"] = errors
            };
        }
    }

    public TaskReportRecord SaveReport(string taskId, string outcome, string summary, string? body, string? modelFile)
    {
        Directory.CreateDirectory(_reportsDir);
        var safeId = new string(taskId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(safeId)) safeId = "report_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        if (safeId.Length > 80) safeId = safeId[..80];

        var mdPath = Path.Combine(_reportsDir, safeId + ".md");
        var jsonPath = Path.Combine(_reportsDir, safeId + ".json");

        var rec = new TaskReportRecord
        {
            TaskId = taskId,
            Outcome = outcome,
            Summary = summary,
            Body = body ?? "",
            ModelFile = modelFile,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ReportPath = mdPath
        };

        var sb = new StringBuilder();
        sb.AppendLine($"# {summary}");
        sb.AppendLine();
        sb.AppendLine($"- **Task ID**: `{taskId}`");
        sb.AppendLine($"- **Outcome**: `{outcome}`");
        sb.AppendLine($"- **Timestamp (UTC)**: `{rec.CreatedAtUtc:O}`");
        if (!string.IsNullOrWhiteSpace(modelFile))
            sb.AppendLine($"- **Model**: `{modelFile}`");
        if (!string.IsNullOrWhiteSpace(body))
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine(body);
        }

        File.WriteAllText(mdPath, sb.ToString(), new UTF8Encoding(false));
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(rec, JsonOpts), new UTF8Encoding(false));
        return rec;
    }

    public List<TaskReportRecord> GetReportHistory(int limit = 20)
    {
        if (!Directory.Exists(_reportsDir))
            return [];

        var list = new List<TaskReportRecord>();
        foreach (var jf in Directory.EnumerateFiles(_reportsDir, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize<TaskReportRecord>(File.ReadAllText(jf), JsonOpts);
                if (r is not null) list.Add(r);
            }
            catch { }
        }
        return list.OrderByDescending(r => r.CreatedAtUtc).Take(limit).ToList();
    }
}
