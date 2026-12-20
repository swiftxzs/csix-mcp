using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.BridgeControls;

namespace CSiBridge.Mcp;

internal static class BridgeDiagnostics
{
    const int Version = 1;
    const string Status = "provisional";
    const string Warning = "Separate batch controls only. Bridge equivalence is unverified. No combined envelope or design verdict.";

    internal sealed record Trace(int Batch, string File, int Row, string Model, string ResultsSha256, string ModelSha256);
    internal sealed record Control(Location Location, string DemandSet, string Combination, string Step,
        double Value, Dictionary<string,double> Associated, int Ties, Trace[] Sources)
    {
        public string Verification => Status;
    }

    internal static string Cell(string value)
    {
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' ||
            value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // Collapse identical repeated service assignments only. Preserve each native source.
    internal static IEnumerable<Control> PerBatch(Location key, List<Record> records, JsonArray batches)
    {
        var controls = records.GroupBy(r => r.Batch).SelectMany(group =>
        {
            var tied = Controls(key.Field, group.ToList());
            return tied.Select(row => (row, ties: tied.Length));
        });
        foreach (var group in controls.GroupBy(x => (batch: key.Field.StartsWith("Stress",StringComparison.Ordinal) ? 0 : x.row.Batch,
            x.row.Set, x.row.Combo, x.row.Step, x.row.Value, x.ties, associated: JsonSerializer.Serialize(x.row.Associated))))
        {
            var first = group.First().row;
            var traces = group.Select(x =>
            {
                var batch = batches[x.row.Batch-1]!;
                var verification = batch["verification"]!;
                return new Trace(x.row.Batch, x.row.File, x.row.Row, (string)batch["model"]!,
                    (string)verification["results_sha256"]!, (string)verification["output_sha256"]!);
            }).ToArray();
            yield return new(key, first.Set, first.Combo, first.Step, first.Value, first.Associated, group.Key.ties, traces);
        }
    }

    internal static object Export(string id, string? home = null)
    {
        var job = BridgeJob.Get(id,home);
        var state = (string?)job["state"];
        if ((bool?)job["active"] != false || state is not ("verified" or "cancelled" or "failed"))
            throw new InvalidDataException("Wait for an inactive job with a known terminal state.");
        var root = (string)job["directory"]!;
        var evidence = job["evidence"]!;
        var identity = evidence["identity"]!.Deserialize<BridgeEvidence.Identity>()!;
        if (!CsiBridgeCom.Units.ContainsKey(identity.Units) || string.IsNullOrWhiteSpace(identity.Bridge) ||
            string.IsNullOrWhiteSpace(identity.Build) || string.IsNullOrWhiteSpace(identity.Code))
            throw new InvalidDataException("Missing model identity or units.");
        var batches = job["batches"]!.AsArray();
        int verified = (int)job["last_verified_batch"]!;
        if (verified < 1 || verified > batches.Count || state=="verified" && verified!=batches.Count)
            throw new InvalidDataException("No usable verified batch prefix.");
        var files = new List<(int,string)>();
        var covered = new HashSet<BridgeBatches.Demand>();
        var planned = evidence["demands"]!.Deserialize<HashSet<BridgeBatches.Demand>>()!;
        for (int i=1; i<=verified; i++)
        {
            var batch = batches[i-1]!;
            string dir = Path.Combine(root,$"batch-{i}");
            string file = Path.Combine(dir,"results.json");
            if ((int?)batch["batch"]!=i || (string?)batch["state"]!="verified" ||
                (string?)batch["results"]!=$"batch-{i}/results.json" || (string?)batch["model"]!=$"batch-{i}/design.bdb" ||
                ((string?)batch["verification"]?["output_sha256"])?.Length!=64 ||
                ((string?)batch["verification"]?["results_sha256"])?.Length!=64)
                throw new InvalidDataException($"Batch {i} lacks verified source fingerprints. Run a new design job.");
            covered.UnionWith(batch["assignments"]!.Deserialize<BridgeBatches.Demand[]>()!);
            BridgeJob.Plain(dir);
            BridgeJob.Plain(file);
            files.Add((i,file));
        }
        if (!covered.IsSubsetOf(planned) || state=="verified" && !planned.SetEquals(covered))
            throw new InvalidDataException("Batch assignments do not match the approved job.");
        var groups = Read(files,evidence,batches);
        var controls = groups.SelectMany(pair=>PerBatch(pair.Key,pair.Value,batches)).ToArray();
        if (controls.Length==0) throw new InvalidDataException("No traceable controls.");
        int traces = controls.Sum(c=>c.Sources.Length);
        bool complete = state=="verified" && (bool?)job["coverage_verified"]==true;
        var reasons = new List<string> { "unverified_governing_rules", "unverified_bridge_precision" };
        if (!complete) reasons.Add("incomplete_coverage");
        var missing = planned.Except(covered).ToArray();
        string path = Path.Combine(root,"diagnostics-"+Guid.NewGuid().ToString("N"));
        string temp = path+".tmp";
        Directory.CreateDirectory(temp);
        try
        {
            var report = new { schema_version=Version, withholding_reasons=reasons, job_id=id, identity, job_state=state, verified_batches=verified,
                planned_batches=batches.Count, coverage_verified=complete, combined_report=false, equivalence="unverified",
                missing_assignments=missing, warning=Warning, controls };
            using (var stream=File.Create(Path.Combine(temp,"diagnostics.json")))
                JsonSerializer.Serialize(stream,report);
            using (var writer=new StreamWriter(Path.Combine(temp,"diagnostics.csv"),false,new UTF8Encoding(true)))
            {
                writer.WriteLine("SchemaVersion,JobId,Verification,CombinedReport,CoverageVerified,Bridge,Build,Code,Units,Table,Request,Station,Side,Girder,Part,Point,Field,Set,Combo,Step,Value,Associated,Ties,Batch,File,Row,Model,ResultsSHA256,ModelSHA256");
                foreach (var control in controls)
                {
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    var k=control.Location;
                    string[] names=[id,Status,"false",complete?"true":"false",identity.Bridge,identity.Build,identity.Code,identity.Units,
                        k.Table,k.Request,k.Station,k.Side,k.Girder,k.Part,k.Point,k.Field,control.DemandSet,control.Combination,control.Step];
                    string prefix=Version+","+string.Join(",",names.Select(Cell))+","+control.Value.ToString("R",CultureInfo.InvariantCulture)+
                        ","+Cell(JsonSerializer.Serialize(control.Associated));
                    foreach (var trace in control.Sources)
                        writer.WriteLine(prefix+FormattableString.Invariant($",{control.Ties},{trace.Batch},{Cell(trace.File)},{trace.Row},{Cell(trace.Model)},{trace.ResultsSha256},{trace.ModelSha256}"));
                }
            }
            StaExecutor.Token.ThrowIfCancellationRequested();
            Directory.Move(temp,path);
        }
        catch
        {
            File.Delete(Path.Combine(temp,"diagnostics.json"));
            File.Delete(Path.Combine(temp,"diagnostics.csv"));
            Directory.Delete(temp);
            throw;
        }
        return new { schema_version=Version, withholding_reasons=reasons, job_id=id, verified_batches=verified, planned_batches=batches.Count,
            coverage_verified=complete, combined_report=false, verification=Status, warning=Warning,
            missing_assignments=missing.Length, controls=controls.Length, traces, json=Path.Combine(path,"diagnostics.json"), csv=Path.Combine(path,"diagnostics.csv") };
    }
}
