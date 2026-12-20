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

    sealed record Evidence(string Root,string State,BridgeEvidence.Identity Identity,JsonArray Batches,
        int Verified,bool Complete,BridgeBatches.Demand[] Missing,List<string> Reasons,Control[] Controls);

    static Evidence Load(string id,string? home,int? selected=null)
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
        if (selected is int number && (number<1 || number>verified))
            throw new ArgumentException($"Choose one verified batch from 1 through {verified}.");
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
            if (selected!=null && selected!=i) continue;
            BridgeJob.Plain(dir);
            BridgeJob.Plain(file);
            files.Add((i,file));
        }
        if (!covered.IsSubsetOf(planned) || state=="verified" && !planned.SetEquals(covered))
            throw new InvalidDataException("Batch assignments do not match the approved job.");
        var groups = Read(files,evidence,batches);
        var controls = groups.SelectMany(pair=>PerBatch(pair.Key,pair.Value,batches)).ToArray();
        if (controls.Length==0) throw new InvalidDataException("No traceable controls.");
        bool complete = state=="verified" && (bool?)job["coverage_verified"]==true;
        var reasons = new List<string> { "unverified_governing_rules", "unverified_bridge_precision" };
        if (!complete) reasons.Add("incomplete_coverage");
        var missing = planned.Except(covered).ToArray();
        return new(root,state!,identity,batches,verified,complete,missing,reasons,controls);
    }

    internal static object Envelope(string id,JsonObject args,string? home=null)
    {
        int number=(int?)args["batch"] ?? 0, offset=(int?)args["cursor"] ?? 0, limit=(int?)args["limit"] ?? 20;
        if (number<1 || offset<0 || limit is <1 or >100) throw new ArgumentException("Invalid batch or page.");
        string? field=(string?)args["field"];
        if (field is not (null or "DemandMin" or "DemandMax" or "StressMin" or "StressMax" or "DCRatio"))
            throw new ArgumentException("Unsupported control field.");
        var data=Load(id,home,number);
        bool Match(string key,string value) => args[key]==null || (string?)args[key]==value;
        bool Include(Location k) => Match("request",k.Request) && Match("station",k.Station) &&
            Match("side",k.Side) && Match("girder",k.Girder) && Match("part",k.Part) &&
            Match("point",k.Point) && Match("field",k.Field);
        var filtered=data.Controls.Where(c=>Include(c.Location)).ToArray();
        if (offset>filtered.Length) throw new ArgumentException("Cursor exceeds matching controls.");
        var page=filtered.Skip(offset).Take(limit).ToArray();
        return new {
            schema_version=Version,job_id=id,batch=number,identity=data.Identity,job_state=data.State,
            job_coverage_verified=data.Complete,verified_batches=data.Verified,planned_batches=data.Batches.Count,
            missing_assignments=data.Missing.Length,verification=Status,combined_report=false,equivalence="unverified",
            withholding_reasons=data.Reasons,warning=Warning,
            scope="Selected batch result hash and coverage checked. Job coverage is from the manifest.",
            available_fields=data.Controls.Select(c=>c.Location.Field).Distinct().Order(StringComparer.Ordinal),
            total=filtered.Length,next_cursor=offset+page.Length<filtered.Length?(int?)(offset+page.Length):null,
            controls=page
        };
    }

    internal static object Export(string id, string? home = null)
    {
        var (root,state,identity,batches,verified,complete,missing,reasons,controls)=Load(id,home);
        int traces=controls.Sum(c=>c.Sources.Length);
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
