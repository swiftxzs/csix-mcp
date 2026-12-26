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

    static Demand[] Demands(CsiBridgeCom c, ICollection<string> requests) => BridgeDemands.Table(c, "Bridge DesReqSuper 03 - Demand Sets")
        .Where(r => requests.Contains(Field(r, "DesReqName"), CI))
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

    /// <summary>Station sides that CSI should design for each request. Fails on anything it cannot place exactly.</summary>
    internal static Dictionary<string, HashSet<Cut>> Scope(IEnumerable<Row> ranges, string[] requests, HashSet<Cut> cuts)
    {
        double Number(string text, string context)
        {
            Require(CsiBridgeTools.TryNumber(text, out double value), $"Unreadable station in {context}.");
            return value;
        }
        var stations = cuts.ToDictionary(c => c, c => Number(c.Station, "section cuts"));
        var byRequest = ranges.ToLookup(r => Field(r, "DesReqName"), CI);
        var scope = new Dictionary<string, HashSet<Cut>>();
        foreach (var request in requests)
        {
            var selected = new HashSet<Cut>();
            Require(byRequest[request].Any(), $"Missing station range for {request}.");
            foreach (var r in byRequest[request])
            {
                string side = Field(r, "Location"), from = Field(r, "StartType"), to = Field(r, "EndType");
                Require(side is "Both" or "Before" or "After" && from is "Bridge Start" or "User Defined" && to is "Bridge End" or "User Defined",
                    $"Unsupported station range for {request}.");
                double start = from == "User Defined" ? Number(Field(r, "StartSta"), request) : double.NegativeInfinity;
                double end = to == "User Defined" ? Number(Field(r, "EndSta"), request) : double.PositiveInfinity;
                Require(start <= end, $"Reversed station range for {request}.");
                foreach (var (cut, at) in stations)
                {
                    // Displayed stations are rounded, so a near miss at a limit cannot be classified.
                    Require(new[] { start, end }.All(limit => at == limit || Math.Abs(at - limit) > 1e-3),
                        $"Station {cut.Station} is too close to a range limit of {request}.");
                    if ((side == "Both" || side == cut.Side) && at >= start && at <= end) selected.Add(cut);
                }
            }
            Require(selected.Count > 0, $"No section cuts in the station range for {request}.");
            scope.Add(request, selected);
        }
        return scope;
    }

    internal static Dictionary<string, HashSet<Cut>> ReadScope(System.Text.Json.Nodes.JsonNode evidence)
    {
        var cuts = evidence["cuts"]!.Deserialize<HashSet<Cut>>()!;
        return evidence["types"]!.AsObject().ToDictionary(p => p.Key, p => evidence["request_cuts"]?[p.Key]?.Deserialize<HashSet<Cut>>() ?? cuts);
    }

    internal static void ValidateInputs(CsiBridgeCom c, string name, string[] requests, Demand[] demands, Member[] members, HashSet<Cut> cuts,
        Dictionary<string, HashSet<Cut>> scope)
    {
        var ready = BridgeDemands.Inspect(c, name, true);
        Require(ready["can_proceed"] is true, "Resolve bridge demand issues first: " + JsonSerializer.Serialize(ready["issues"]));
        var actual = Demands(c, requests);
        Require(actual.Length == demands.Length && actual.ToHashSet().SetEquals(demands) &&
            Cuts(c, name).SetEquals(cuts), "Demand assignments or cuts changed.");
        var current = Scope(BridgeDemands.Table(c, "Bridge DesReqSuper 02 - Station Ranges"), requests, cuts);
        Require(scope.Count == current.Count && scope.All(p => current.TryGetValue(p.Key, out var found) && found.SetEquals(p.Value)), "Station ranges changed.");
        ValidateMembers(members, Members(c));
    }

    internal static void ValidateMembers(Member[] members, Member[] actual)
    {
        var observed = actual.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Require(observed.Values.Sum() == members.Length && members.GroupBy(x => x).All(g => observed.GetValueOrDefault(g.Key) == g.Count()),
            "Combination members or factors changed.");
    }

    internal static void ValidateCoverage(IEnumerable<Row> rows, string[] requests, HashSet<Cut> cuts, bool status) =>
        ValidateCoverage(rows, requests.ToDictionary(r => r, _ => cuts), status ? cuts : null);

    /// <summary>
    /// Pass all bridge cuts to check a status table. CSI lists every cut there, with 0 for a completed design
    /// and 53 for a cut outside the requested ranges. Result tables list requested cuts only.
    /// </summary>
    internal static void ValidateCoverage(IEnumerable<Row> rows, IReadOnlyDictionary<string, HashSet<Cut>> scope, HashSet<Cut>? all)
    {
        var byRequest = rows.ToLookup(r => Field(r, "DesReqName"));
        Require(byRequest.Count == scope.Count, "Unexpected design result request count.");
        foreach (var (request, cuts) in scope)
        {
            var set = byRequest[request].ToArray();
            var found = set.Select(r => (Cut: new Cut(Field(r, "Station"), Field(r, "Location")), Status: Field(r, "Status"))).ToArray();
            Require(all == null || found.Length == all.Count && all.SetEquals(found.Select(f => f.Cut)) &&
                found.All(f => f.Status == (cuts.Contains(f.Cut) ? "0" : "53")),
                $"Missing, duplicate or unsuccessful design status for {request}.");
            Require(all != null || cuts.SetEquals(found.Select(f => f.Cut)),
                $"Incomplete station coverage for {request}.");
        }
    }

    internal static Row Results(CsiBridgeCom c, string name, Dictionary<string, string> types, Dictionary<string, HashSet<Cut>> scope, HashSet<Cut> cuts, string folder, object evidence)
    {
        var info = c.Checked("BridgeDesign.GetRequestsSuper", new object[] { name }).Outputs;
        Require(info["RequestName"] is List<object?> names && names.Count == types.Count && types.Keys.ToHashSet().SetEquals(names.Select(x => x?.ToString() ?? "")) &&
            info["RequestStatus"] is List<object?> statuses && statuses.Count == types.Count && statuses.All(x => Convert.ToInt32(x, System.Globalization.CultureInfo.InvariantCulture) == 4),
            "Not all requests completed.");
        // Rows of other bridges in the same model stay outside this job.
        List<Row> Own(string key) => BridgeDemands.Table(c, key).Where(r => CI.Equals(Field(r, "BridgeObj"), name)).ToList();
        var status = Own("Bridge Super Design - Design Result Status");
        ValidateCoverage(status, scope, cuts);
        var inventory = c.Checked("DatabaseTables.GetAvailableTables").Outputs;
        var keys = CsiBridgeCom.RowsFromColumns(inventory, CsiBridgeCom.CountKey(inventory)).Select(r => Field(r, "TableKey"))
            .Where(k => k.StartsWith("Bridge Super Design ", StringComparison.Ordinal)).ToArray();
        var tables = new Dictionary<string, List<Row>> { ["status"] = status };
        foreach (var (request, type) in types)
        {
            var suffix = type.Replace("CTBeam", "ConcTBeam").Replace("Shear", "Shear-Result");
            var key = keys.SingleOrDefault(k => k.EndsWith(" - " + suffix, StringComparison.Ordinal))
                ?? throw new CsiError("Missing or unsupported design table " + suffix);
            var rows = Own(key);
            ValidateCoverage(rows, new Dictionary<string, HashSet<Cut>> { [request] = scope[request] }, null);
            tables.Add(key, rows);
        }
        BridgeEvidence.ValidateRows(name, tables);
        BridgeJob.Atomic(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(new { schema_version = 2, evidence, tables }));
        return new Row { ["rows"] = tables.ToDictionary(t => t.Key, t => t.Value.Count), ["requests_completed"] = types.Count };
    }

    // CSiBridge 27.1 designs with LRFD 2024 but exposes only its status table, so results cannot be read back.
    internal static string? CodeWarning(string code)
    {
        if (CI.Equals(code, "AASHTO LRFD 2024"))
            throw new CsiError("Batch design does not support AASHTO LRFD 2024. The tested CSiBridge build exposes no numerical result tables for it.");
        return code is "AASHTO LRFD 2020" or "AASHTO LRFD 2017" ? null :
            $"No uninterrupted reference comparison covers batches with {code}. Compare the results with a normal design run.";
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

    // Native timeouts are ceilings. Forecast from completed design + read-back cycles only.
    internal static string? BudgetWarning(TimeSpan remaining, int timeout, int pending, int completed, TimeSpan cycles)
    {
        if (pending <= 0) return null;
        double estimate = completed > 0 ? cycles.TotalSeconds / completed * pending : 0;
        if (completed > 0 && estimate >= remaining.TotalSeconds)
            return $"At the measured pace, {pending} remaining batches need about {estimate:F0}s including verification.";
        if (remaining.TotalSeconds <= timeout)
            return $"The gateway may expire before the next {timeout}s native deadline and verification.";
        return null;
    }

    internal static void CheckBatchDeadline(int batch, TimeSpan elapsed, int timeout)
    {
        if (elapsed.TotalSeconds >= timeout) throw new TimeoutException($"Batch {batch} exceeded {timeout}s");
    }

    internal static async Task<object?> Run(CsiBridgeCom source, string name, int timeout, int? testSize = null, bool reverse = false, bool background = false, string? resume = null)
    {
        if (timeout is < 1 or > 3600) throw new ArgumentException("batch_timeout_sec must be 1..3600");
        var previous = resume == null ? null : BridgeJob.Previous(resume);
        var budget = background ? null : StaExecutor.Deadline;
        var overall = Stopwatch.StartNew();
        var input = await source.Sta.RunAsync(() =>
        {
            var path = source.ModelFile()!;
            Require(Path.GetExtension(path).Equals(".bdb", StringComparison.OrdinalIgnoreCase) &&
                Engineering.Names(source, "BridgeModeler_1.BridgeObject.GetNameList").Contains(name),
                "Save the BDB and specify an exact bridge object name.");
            var types = BridgeDemands.Table(source, "Bridge DesReqSuper 01 - General").Where(r => Field(r, "BridgeObj") == name)
                .ToDictionary(r => Field(r, "DesReqName"), r => Field(r, "CheckType"));
            var family = new[] { "CBox2", "CTBeam", "PCComp" }.SingleOrDefault(f =>
                types.Values.ToHashSet().SetEquals(new[] { f + "Flexure", f + "Shear", f + "Stress" }));
            Require(types.Count == 3 && family != null, "Expected concrete box, tee or precast I flexure, shear and stress requests.");
            var active = BridgeEvidence.Read(source, name);
            CodeWarning(active.Code);
            var demands = Demands(source, types.Keys);
            var members = Members(source);
            var cuts = Cuts(source, name);
            var scope = Scope(BridgeDemands.Table(source, "Bridge DesReqSuper 02 - Station Ranges"), types.Keys.ToArray(), cuts);
            ValidateInputs(source, name, types.Keys.ToArray(), demands, members, cuts, scope);
            Require(types.Keys.ToHashSet().SetEquals(demands.Select(d => d.Request)), "Unexpected demand requests.");
            var plan = Plan(reverse ? demands.Reverse().ToArray() : demands, members, testSize ?? (family == "PCComp" ? 8 : 1));
            var receipt = source.SavedAnalysis;
            Require(previous != null || receipt != null && CI.Equals(receipt.Path, path) && source.AnalyzedRevision == source.ModelRevision,
                "Unverified analysis. Run run_analysis and save_model in this session before batching.");
            return (path, types, demands, members, cuts, scope, plan, identity: active, files: previous == null ? receipt!.Files : BridgeEvidence.Inventory(path));
        });
        // Full-length jobs keep the earlier evidence layout so that retained jobs stay resumable.
        bool partial = input.scope.Values.Any(v => !v.SetEquals(input.cuts));
        object evidence = partial
            ? new { source_file = input.path, input.identity, input.files, input.types, input.cuts, input.demands, input.members, request_cuts = input.scope }
            : new { source_file = input.path, input.identity, input.files, input.types, input.cuts, input.demands, input.members };
        int skip = previous == null ? 0 : BridgeJob.Reusable(previous, evidence, input.plan);
        var product = source.ProductCfg;
        var installDir = source.InstallDir;
        var reservation = BridgeJob.Reserve();
        BridgeJob job;
        try { job = new BridgeJob(evidence, input.plan, parent:resume); }
        catch { reservation.Dispose(); throw; }
        if (!background) return await Execute();
        var thread = new Thread(() =>
        {
            try { Execute().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.Error.WriteLine($"Bridge job {job.Id}: {ex.Message}"); }
        }) { Name = "CSiBridge design job", IsBackground = false };
        try
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            using (ExecutionContext.SuppressFlow()) thread.Start();
        }
        catch (Exception ex)
        {
            try { job.Fail(ex,false,true); }
            finally { job.Dispose(); reservation.Dispose(); }
            throw;
        }
        return new { job_id = job.Id, parent_job_id = resume, status_tool = "get_bridge_design_job" };

        async Task<object?> Execute()
        {
            using var reserved = reservation;
            using var activeJob = job;
            var root = job.Root;
            bool uncertain = false;
            var exe = Path.Combine(installDir, "CSiBridge.exe");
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
                using var c = new CsiBridgeCom(product);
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
                var actual = BridgeEvidence.Read(c, name);
                BridgeEvidence.CheckIdentity(input.identity, actual);
                var types = BridgeDemands.Table(c, "Bridge DesReqSuper 01 - General").Where(r => Field(r, "BridgeObj") == name).ToList();
                Require(types.Select(r => Field(r, "DesReqName")).Distinct().Count() == input.types.Count && types.Count == input.types.Count && types.All(r =>
                    input.types.GetValueOrDefault(Field(r, "DesReqName")) == Field(r, "CheckType")), "Request types changed.");
                ValidateInputs(c, name, input.types.Keys.ToArray(), demands, members, input.cuts, input.scope);
            }
            void CheckPart(CsiBridgeCom c, Part part) => Check(c, part.Demands,
                input.members.Where(m => part.Keep.Contains(m.Parent)).ToArray());

            var prepared = new BridgeEvidence.Stamp[input.plan.Length][];

            try
            {
                BridgeJob.Space(input.files.Sum(f => f.Bytes), input.plan.Length, new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace);
                Log($"Preparing {input.plan.Length} copies in {root}");
                // Snapshot only the model and its own CSI analysis sidecars. A BDB by itself
                // can reopen unlocked with BufferFileIn warnings and no usable case data.
                string snapshot = Path.Combine(root, "source.BDB");
                BridgeEvidence.Copy(input.path, snapshot, input.files);
                job.Record(root);
                if (previous != null)
                {
                    using var parentLease = BridgeJob.ProtectReuse(previous);
                    for (int i = 0; i < skip; i++)
                    {
                        job.Poll(token);
                        results.Add(job.Reuse(previous,i,Model(i)));
                        Log($"Reused verified batch {i+1}");
                    }
                }
                if (skip < input.plan.Length) await Worker(c =>
                {
                    for (int i = skip; i < input.plan.Length; i++)
                    {
                        job.Poll(token);
                        var part = input.plan[i];
                        Directory.CreateDirectory(Path.GetDirectoryName(Model(i))!);
                        job.Step(i, "preparing", $"preparing batch {i + 1}");
                        McpServer.ReportProgress(i + 1, input.plan.Length * 3.0, $"Preparing batch {i + 1}/{input.plan.Length}");
                        BridgeEvidence.Copy(snapshot, Model(i), input.files);
                        Open(c, i);
                        Log($"Preparing batch {i + 1}, {part.Keep.Count} combinations");
                        Require(c.IsModelLocked(), "Copied analysis is not locked. Reanalyze and save before retrying.");
                        Check(c, input.demands, input.members);
                        // Requests of other bridges would extend the run and block removal of unused combinations.
                        foreach (var other in Engineering.Names(c, "BridgeDesign.Request.GetNameList")
                            .Except(input.types.Keys, CI).Where(r => !CI.Equals(c.Checked("BridgeDesign.Request.GetBridgeObject", new object[] { r }).Outputs.Values.OfType<string>().FirstOrDefault(), name)))
                            c.Checked("BridgeDesign.Request.Delete", new object[] { other });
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
                var cycles = Stopwatch.StartNew();
                bool warned = false;
                for (int i = skip; i < input.plan.Length; i++)
                {
                    job.Poll(token);
                    if (!warned && budget != null &&
                        BudgetWarning(budget.Remaining, timeout, input.plan.Length - i, i - skip, cycles.Elapsed) is string warning)
                    {
                        Log($"Warning: {warning} For long runs use start_bridge_design_job.");
                        warned = true;
                    }
                    job.Step(i, "running", $"launch batch {i + 1}");
                    BridgeEvidence.Verify(input.path, input.files);
                    BridgeEvidence.Verify(Model(i), prepared[i]);
                    var modified = File.GetLastWriteTimeUtc(Model(i));
                    job.Poll(token);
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
                        McpServer.ReportProgress(input.plan.Length + i + 1, input.plan.Length * 3.0, $"Running native design batch {i + 1}/{input.plan.Length} (PID {p.Id})");
                        Log($"Design {i + 1}/{input.plan.Length}, PID {p.Id}");
                        while (!p.HasExited)
                        {
                            job.Poll(token);
                            var elapsed = watch.Elapsed;
                            CheckBatchDeadline(i + 1, elapsed, timeout);
                            int waitMs = Math.Min(1000, (int)Math.Ceiling(timeout * 1000 - elapsed.TotalMilliseconds));
                            if (p.WaitForExit(waitMs)) break;
                            if ((int)watch.Elapsed.TotalSeconds % 15 == 0)
                            {
                                // A process can exit between the timed wait and reading CPU usage.
                                try { Log($"Batch {i + 1}, elapsed {watch.Elapsed.TotalSeconds:F0}s, CPU {p.TotalProcessorTime.TotalSeconds:F0}s"); }
                                catch (InvalidOperationException) when (p.HasExited) { break; }
                            }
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
                    job.Poll(token);
                    job.Step(i, "verifying", $"read-back batch {i + 1}");
                    await Worker(c =>
                    {
                        Require(BridgeEvidence.Hash(Model(i)) == (string?)results[i]["output_sha256"],
                            "Saved output changed before read-back.");
                        Open(c, i);
                        CheckPart(c, input.plan[i]);
                        results[i]["verified"] = Results(c, name, input.types, input.scope, input.cuts, Path.GetDirectoryName(Model(i))!,
                            new { source = evidence, batch = i + 1, assignments = input.plan[i].Demands });
                    });
                    // CSI refreshes the .bbk on read-back. Capture final sidecars after disconnect.
                    Require(BridgeEvidence.Hash(Model(i)) == (string?)results[i]["output_sha256"],
                        "Saved output changed during read-back.");
                    job.Record(Path.GetDirectoryName(Model(i))!);
                    results[i]["results_sha256"] = BridgeEvidence.Hash(Path.Combine(Path.GetDirectoryName(Model(i))!, "results.json"));
                    job.Step(i, "verified", $"verified batch {i + 1}", verified: results[i]);
                    Log($"Verified batch {i + 1}");
                }
                job.Poll(token);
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
                    ["request_station_sides"] = input.scope.ToDictionary(p => p.Key, p => p.Value.Count),
                    ["coverage_verified"] = true,
                    ["scope"] = "Last saved BDB. Separate envelopes only. Completion does not establish structural adequacy or equivalence to one design run."
                };
                if (CodeWarning(input.identity.Code) is { } untested) summary["warnings"] = new[] { untested };
                job.Poll(token);
                BridgeJob.Atomic(Path.Combine(root, "summary.json"), JsonSerializer.Serialize(summary));
                job.Complete();
                // Keep the full combination graph on disk so large precast jobs fit the MCP response budget.
                summary["evidence"] = new { input.identity, input.files, summary_file = Path.Combine(root, "summary.json") };
                return summary;
            }
            catch (Exception e)
            {
                job.Fail(e, uncertain, token.IsCancellationRequested || e is OperationCanceledException);
                throw new CsiError($"Unverified design during {job.Phase}: {e.Message}",
                    e is TimeoutException ? CsiErrorCode.OPERATION_TIMEOUT : CsiErrorCode.VERIFICATION_FAILED, job.Hint);
            }
        }
    }
}
