using System.Diagnostics;
using System.Text.Json;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

// Only disposable copies are edited. Each result envelope belongs to one partition.
internal static class BridgeBatches
{
    internal record Demand(string Request, string Set, string Combo);
    internal record Member(string Parent, string Child, string Type, string Factor, string ComboType);
    internal record Part(Demand[] Demands, HashSet<string> Keep);
    internal record Cut(string Station, string Side);
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static string Field(Row row, string key) => row.GetValueOrDefault(key)?.ToString()?.Trim() ?? "";
    static void Require(bool ok, string message)
    {
        if (!ok) throw new CsiError(message, CsiErrorCode.VERIFICATION_FAILED);
    }

    internal static Part[] Plan(Demand[] demands, Member[] members, int size)
    {
        Require(size is >= 1 and <= 8 && demands.Length > 0 &&
            demands.All(d => d.Request != "" && d.Set != "" && d.Combo != "") &&
            demands.DistinctBy(d => (d.Request.ToUpperInvariant(), d.Set.ToUpperInvariant())).Count() == demands.Length,
            "Expected unique, combination-based demand sets.");
        var groups = demands.GroupBy(d => d.Request, CI).Select(g => g.ToArray()).ToArray();
        int count = (groups.Max(g => g.Length) - 1) / size + 1;
        Require(count <= 64, "More than 64 design partitions requested.");
        var lookup = members.ToLookup(m => m.Parent, CI);
        return Enumerable.Range(0, count).Select(i =>
        {
            // Every request must remain runnable, even when it has fewer sets.
            var subset = groups.SelectMany(g => g.Where((_, j) => j % count == i).DefaultIfEmpty(g[0])).ToArray();
            var keep = new HashSet<string>(CI);
            var stack = new HashSet<string>(CI);
            void Visit(string key)
            {
                if (keep.Contains(key)) return;
                Require(stack.Count < 64 && stack.Add(key) && lookup.Contains(key), $"Missing or cyclic combination {key}");
                foreach (var member in lookup[key])
                {
                    Require(member.Child != "" && member.Factor != "", $"Invalid member in {key}");
                    if (lookup.Contains(member.Child) || member.Type.Contains("Combo", StringComparison.OrdinalIgnoreCase)
                        || CI.Equals(member.Type, "Combination")) Visit(member.Child);
                }
                stack.Remove(key);
                keep.Add(key);
            }
            foreach (var d in subset) Visit(d.Combo);
            return new Part(subset, keep);
        }).ToArray();
    }

    static Demand[] Demands(CsiBridgeCom c) => BridgeDemands.Table(c, "Bridge DesReqSuper 03 - Demand Sets")
        .Select(r => new Demand(Field(r, "DesReqName"), Field(r, "DmndSet"), Field(r, "Combo"))).ToArray();
    static Member[] Members(CsiBridgeCom c) => BridgeDemands.Table(c, "Combination Definitions")
        .Select(r => new Member(Field(r, "ComboName"), Field(r, "CaseName"), Field(r, "CaseType"),
            Field(r, "ScaleFactor"), Field(r, "ComboType"))).ToArray();
    static HashSet<Cut> Cuts(CsiBridgeCom c, string name)
    {
        var rows = BridgeDemands.Table(c, "Bridge Section Cuts 01 - General").Where(r => Field(r, "BridgeObj") == name).ToArray();
        var cuts = rows.Select(r => new Cut(Field(r, "Distance"), Field(r, "LocType"))).ToHashSet();
        Require(cuts.Count > 0 && cuts.Count == rows.Length && cuts.All(x => x.Station != "" && x.Side is "Before" or "After"),
            "Expected unique bridge station sides.");
        return cuts;
    }

    static void ValidateInputs(CsiBridgeCom c, string name, string[] requests, Demand[] demands, Member[] members, HashSet<Cut> cuts)
    {
        var ready = BridgeDemands.Inspect(c, name, true);
        Require(ready["can_proceed"] is true, "Resolve bridge demand issues first: " + JsonSerializer.Serialize(ready["issues"]));
        var ranges = BridgeDemands.Table(c, "Bridge DesReqSuper 02 - Station Ranges");
        Require(ranges.Count == 3 && requests.All(n => ranges.Any(r => Field(r, "DesReqName") == n &&
            Field(r, "Location") == "Both" && Field(r, "StartType") == "Bridge Start" && Field(r, "EndType") == "Bridge End")),
            "Only full-length requests with both station sides are supported.");
        var actual = Demands(c);
        Require(actual.Length == demands.Length && actual.ToHashSet().SetEquals(demands) &&
            Cuts(c, name).SetEquals(cuts), "Demand assignments or cuts changed.");
        ValidateMembers(members, Members(c));
    }

    internal static void ValidateMembers(Member[] members, Member[] actual)
    {
        var observed = actual.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Require(observed.Values.Sum() == members.Length && members.GroupBy(x => x).All(g => observed.GetValueOrDefault(g.Key) == g.Count()),
            "Combination members or factors changed.");
    }

    internal static void ValidateCoverage(IEnumerable<Row> rows, string[] requests, HashSet<Cut> cuts, bool status)
    {
        var byRequest = rows.ToLookup(r => Field(r, "DesReqName"));
        Require(byRequest.Count == requests.Length, "Unexpected design result request count.");
        foreach (var request in requests)
        {
            var set = byRequest[request].ToArray();
            Require(!status || set.Length == cuts.Count && set.All(r => Field(r, "Status") == "0"),
                $"Missing, duplicate or unsuccessful design status for {request}.");
            Require(cuts.SetEquals(set.Select(r => new Cut(Field(r, "Station"), Field(r, "Location")))),
                $"Incomplete station coverage for {request}.");
        }
    }

    static Row Results(CsiBridgeCom c, string name, Dictionary<string, string> types, HashSet<Cut> cuts, string folder, object evidence)
    {
        var info = c.Checked("BridgeDesign.GetRequestsSuper", new object[] { name }).Outputs;
        Require(info["RequestName"] is List<object?> names && names.Count == types.Count && types.Keys.ToHashSet().SetEquals(names.Select(x => x?.ToString() ?? "")) &&
            info["RequestStatus"] is List<object?> statuses && statuses.Count == types.Count && statuses.All(x => Convert.ToInt32(x) == 4),
            "Not all requests completed.");
        var status = BridgeDemands.Table(c, "Bridge Super Design - Design Result Status");
        ValidateCoverage(status, types.Keys.ToArray(), cuts, true);
        var inventory = c.Checked("DatabaseTables.GetAvailableTables").Outputs;
        var keys = CsiBridgeCom.RowsFromColumns(inventory, CsiBridgeCom.CountKey(inventory)).Select(r => Field(r, "TableKey"))
            .Where(k => k.StartsWith("Bridge Super Design ", StringComparison.Ordinal)).ToArray();
        var tables = new Dictionary<string, List<Row>> { ["status"] = status };
        foreach (var (request, type) in types)
        {
            var suffix = type.Replace("CTBeam", "ConcTBeam").Replace("Shear", "Shear-Result");
            var key = keys.SingleOrDefault(k => k.EndsWith(" - " + suffix, StringComparison.Ordinal))
                ?? throw new CsiError("Missing or unsupported design table " + suffix);
            var rows = BridgeDemands.Table(c, key);
            ValidateCoverage(rows, [request], cuts, false);
            tables.Add(key, rows);
        }
        BridgeEvidence.ValidateRows(name, tables);
        BridgeJob.Atomic(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(new { schema_version = 2, evidence, tables }));
        return new Row { ["rows"] = tables.ToDictionary(t => t.Key, t => t.Value.Count), ["requests_completed"] = types.Count };
    }

    internal static void StartWorker(Action start)
    {
        try { start(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new CsiError($"CSI startup failed. Check installation and license availability. {ex.Message}");
        }
    }

    internal static Process StartNative(ProcessStartInfo info)
    {
        try { return Process.Start(info) ?? throw new InvalidOperationException("Missing native process"); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new CsiError($"Cannot start CSiBridge. Check installation, permissions and license availability. {e.Message}");
        }
    }

    internal static void CheckBatchDeadline(int batch, TimeSpan elapsed, int timeout)
    {
        if (elapsed.TotalSeconds >= timeout) throw new TimeoutException($"Batch {batch} exceeded {timeout}s");
    }

    internal static async Task<object?> Run(CsiBridgeCom source, string name, int timeout)
    {
        if (timeout is < 1 or > 3600) throw new ArgumentException("batch_timeout_sec must be 1..3600");
        var budget = StaExecutor.Deadline;
        var overall = Stopwatch.StartNew();
        var input = await source.Sta.RunAsync(() =>
        {
            var path = source.ModelFile()!;
            Require(Path.GetExtension(path).Equals(".bdb", StringComparison.OrdinalIgnoreCase) &&
                Engineering.Names(source, "BridgeModeler_1.BridgeObject.GetNameList").SequenceEqual([name]),
                "Save a single-bridge BDB and specify its exact bridge object name.");
            var types = BridgeDemands.Table(source, "Bridge DesReqSuper 01 - General")
                .ToDictionary(r => Field(r, "DesReqName"), r => Field(r, "CheckType"));
            var family = new[] { "CBox2", "CTBeam", "PCComp" }.SingleOrDefault(f =>
                types.Values.ToHashSet().SetEquals(new[] { f + "Flexure", f + "Shear", f + "Stress" }));
            Require(types.Count == 3 && family != null, "Expected concrete box, tee or precast I flexure, shear and stress requests.");
            var demands = Demands(source);
            var members = Members(source);
            var cuts = Cuts(source, name);
            ValidateInputs(source, name, types.Keys.ToArray(), demands, members, cuts);
            Require(types.Keys.ToHashSet().SetEquals(demands.Select(d => d.Request)), "Unexpected demand requests.");
            var plan = Plan(demands, members, family == "PCComp" ? 8 : 1);
            var receipt = source.SavedAnalysis;
            Require(receipt != null && CI.Equals(receipt.Path, path) && source.AnalyzedRevision == source.ModelRevision,
                "Unverified analysis. Run run_analysis and save_model in this session before batching.");
            return (path, types, demands, members, cuts, plan, identity: BridgeEvidence.Read(source), files: receipt!.Files);
        });
        var evidence = new { source_file = input.path, input.identity, input.files, input.types, input.cuts, input.demands, input.members };
        using var job = new BridgeJob(evidence, input.plan);
        var root = job.Root;
        bool uncertain = false;
        var exe = Path.Combine(source.InstallDir, "CSiBridge.exe");
        var token = StaExecutor.Token;
        var results = new List<Row>();
        void Log(string message)
        {
            var remaining = budget == null ? "disabled" : $"{budget.Remaining.TotalSeconds:F0}s";
            var elapsed = budget?.Elapsed ?? overall.Elapsed;
            var line = $"{DateTimeOffset.UtcNow:O} {message}, total {elapsed.TotalSeconds:F0}s, gateway remaining {remaining}";
            Console.Error.WriteLine(line);
            File.AppendAllText(Path.Combine(root, "progress.log"), line + Environment.NewLine);
        }
        async Task Worker(Action<CsiBridgeCom> work)
        {
            using var c = new CsiBridgeCom(source.ProductCfg);
            uncertain = true;
            await c.Sta.RunAsync(() =>
            {
                try
                {
                    StartWorker(() => c.Connect("start", programPath: exe, visible: false));
                    work(c);
                }
                finally
                {
                    if (c.IsConnected)
                    {
                        StaExecutor.Cleanup(() => c.Disconnect(true));
                        uncertain = token.IsCancellationRequested;
                    }
                }
                return true;
            });
        }
        string Model(int i) => Path.Combine(root, $"batch-{i + 1}", "design.bdb");
        void Open(CsiBridgeCom c, int i)
        {
            c.Checked("File.OpenFile", new object[] { Model(i) });
            Require(CI.Equals(c.ModelFile(), Model(i)), "Wrong scratch model.");
        }
        void Check(CsiBridgeCom c, Demand[] demands, Member[] members)
        {
            var actual = BridgeEvidence.Read(c);
            BridgeEvidence.CheckIdentity(input.identity, actual);
            var types = BridgeDemands.Table(c, "Bridge DesReqSuper 01 - General");
            Require(types.Select(r => Field(r, "DesReqName")).Distinct().Count() == input.types.Count && types.Count == input.types.Count && types.All(r =>
                input.types.GetValueOrDefault(Field(r, "DesReqName")) == Field(r, "CheckType")), "Request types changed.");
            ValidateInputs(c, name, input.types.Keys.ToArray(), demands, members, input.cuts);
        }
        void CheckPart(CsiBridgeCom c, Part part) => Check(c, part.Demands,
            input.members.Where(m => part.Keep.Contains(m.Parent)).ToArray());

        var prepared = new BridgeEvidence.Stamp[input.plan.Length][];

        try
        {
            BridgeJob.Space(input.files.Sum(f => f.Bytes), input.plan.Length, new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace);
            if (budget != null && budget.Remaining.TotalSeconds <= (long)timeout * input.plan.Length)
                Log($"Warning: {input.plan.Length} batches at up to {timeout}s each plus preparation and verification may exceed the gateway deadline.");
            Log($"Preparing {input.plan.Length} copies in {root}");
            // Snapshot only the model and its own CSI analysis sidecars. A BDB by itself
            // can reopen unlocked with BufferFileIn warnings and no usable case data.
            string snapshot = Path.Combine(root, "source.BDB");
            BridgeEvidence.Copy(input.path, snapshot, input.files);
            job.Record(root);
            await Worker(c =>
            {
                for (int i = 0; i < input.plan.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var part = input.plan[i];
                    Directory.CreateDirectory(Path.GetDirectoryName(Model(i))!);
                    job.Step(i, "preparing", $"preparing batch {i + 1}");
                    BridgeEvidence.Copy(snapshot, Model(i), input.files);
                    Open(c, i);
                    Log($"Preparing batch {i + 1}, {part.Keep.Count} combinations");
                    Require(c.IsModelLocked(), "Copied analysis is not locked. Reanalyze and save before retrying.");
                    Check(c, input.demands, input.members);
                    foreach (var d in input.demands.Except(part.Demands))
                        c.Checked("BridgeDesign.Request.Superstructure.DeleteDemand", new object[] { d.Request, d.Set });
                    foreach (var combo in Engineering.Names(c, "RespCombo.GetNameList").Except(part.Keep, CI))
                        c.Checked("RespCombo.Delete", new object[] { combo });
                    c.Checked("File.Save", new object[] { "" });
                    CheckPart(c, part);
                    prepared[i] = BridgeEvidence.Inventory(Model(i));
                    job.Record(Path.GetDirectoryName(Model(i))!);
                    job.Prepared(i);
                }
            });
            for (int i = 0; i < input.plan.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                job.Step(i, "running", $"launch batch {i + 1}");
                BridgeEvidence.Verify(input.path, input.files);
                BridgeEvidence.Verify(Model(i), prepared[i]);
                var modified = File.GetLastWriteTimeUtc(Model(i));
                token.ThrowIfCancellationRequested();
                using var p = StartNative(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ArgumentList = { Model(i), "/B", "P", "/C" }
                });
                var watch = Stopwatch.StartNew();
                try
                {
                    job.Step(i, "running", $"design batch {i + 1}", p);
                    Log($"Design {i + 1}/{input.plan.Length}, PID {p.Id}");
                    while (!p.HasExited)
                    {
                        token.ThrowIfCancellationRequested();
                        CheckBatchDeadline(i + 1, watch.Elapsed, timeout);
                        if (!p.WaitForExit(1000) && (int)watch.Elapsed.TotalSeconds % 15 == 0)
                            Log($"Batch {i + 1}, elapsed {watch.Elapsed.TotalSeconds:F0}s, CPU {p.TotalProcessorTime.TotalSeconds:F0}s");
                    }
                    Require(p.ExitCode == 0, $"Batch {i + 1} exited with {p.ExitCode}. Inspect CSI logs and check license availability.");
                    BridgeEvidence.CheckOutput(Model(i), modified, prepared[i]);
                }
                finally
                {
                    uncertain = true;
                    if (!p.HasExited) { p.Kill(true); p.WaitForExit(10000); }
                    if (p.HasExited)
                    {
                        uncertain = false;
                        job.Exited(i, p.ExitCode, watch.Elapsed.TotalSeconds);
                        job.Record(Path.GetDirectoryName(Model(i))!);
                    }
                }
                results.Add(new Row
                {
                    ["batch"] = i + 1,
                    ["output_sha256"] = BridgeEvidence.Hash(Model(i)),
                    ["seconds"] = watch.Elapsed.TotalSeconds,
                    ["model"] = Model(i),
                    ["combinations"] = input.plan[i].Keep.Count,
                    ["assignments"] = input.plan[i].Demands
                });
                token.ThrowIfCancellationRequested();
                job.Step(i, "verifying", $"read-back batch {i + 1}");
                await Worker(c =>
                {
                    Require(BridgeEvidence.Hash(Model(i)) == (string?)results[i]["output_sha256"],
                        "Saved output changed before read-back.");
                    Open(c, i);
                    CheckPart(c, input.plan[i]);
                    results[i]["verified"] = Results(c, name, input.types, input.cuts, Path.GetDirectoryName(Model(i))!,
                        new { source = evidence, batch = i + 1, assignments = input.plan[i].Demands });
                });
                job.Step(i, "verified", $"verified batch {i + 1}", verified: results[i]);
                Log($"Verified batch {i + 1}");
            }
            token.ThrowIfCancellationRequested();
            job.Finalizing();
            Require(input.plan.SelectMany(p => p.Demands).ToHashSet().SetEquals(input.demands), "Incomplete demand coverage.");

            BridgeEvidence.Verify(input.path, input.files);
            var summary = new Row
            {
                ["schema_version"] = 2, ["evidence"] = evidence, ["job_id"] = job.Id,
                ["source_file"] = input.path,
                ["bridge"] = name,
                ["output_directory"] = root,
                ["batches"] = results,
                ["unique_assignments"] = input.demands.Length,
                ["station_sides"] = input.cuts.Count,
                ["coverage_verified"] = true,
                ["scope"] = "Last saved BDB. Separate envelopes only. Completion does not establish structural adequacy or equivalence to one design run."
            };
            token.ThrowIfCancellationRequested();
            BridgeJob.Atomic(Path.Combine(root, "summary.json"), JsonSerializer.Serialize(summary));
            job.Complete();
            // Keep the full combination graph on disk so large precast jobs fit the MCP response budget.
            summary["evidence"] = new { input.identity, input.files, summary_file = Path.Combine(root, "summary.json") };
            return summary;
        }
        catch (Exception e)
        {
            job.Fail(e, uncertain, token.IsCancellationRequested);
            throw new CsiError($"Unverified design during {job.Phase}: {e.Message}",
                e is TimeoutException ? CsiErrorCode.OPERATION_TIMEOUT : CsiErrorCode.VERIFICATION_FAILED, job.Hint);
        }
    }
}
