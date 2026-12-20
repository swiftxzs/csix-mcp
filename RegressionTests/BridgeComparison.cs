using CSiBridge.Mcp;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class BridgeComparison
{
    internal record Location(string Table, string Request, string Station, string Side, string Girder,
        string Part, string Point, string Field);
    internal record Record(int Batch, string File, int Row, string Set, string Combo, string Step, double Value,
        Dictionary<string,double> Associated);
    internal record Difference(Location Key, Record[] Reference, Record[] Partitioned, double? Delta, string Status);

    static string Text(JsonNode row, string key) => ((string?)row[key])?.Trim() ?? "";
    static double Value(JsonNode row, string key) =>
        double.TryParse(Text(row,key).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) ? value : throw new InvalidDataException($"Missing or invalid {key}");

    static Dictionary<Location,List<Record>> Read(IEnumerable<(int batch,string file)> files, JsonNode evidence)
    {
        var groups = new Dictionary<Location,List<Record>>();
        foreach (var (batch,file) in files)
        {
            var json = JsonNode.Parse(File.ReadAllBytes(file))!;
            if ((int?)json["schema_version"] != 2 || !JsonNode.DeepEquals(json["evidence"]?["source"],evidence))
                throw new InvalidDataException("Different source, units, plan or schema");
            var tables = json["tables"]!.AsObject();
            var cuts = evidence["cuts"]!.Deserialize<HashSet<BridgeBatches.Cut>>()!;
            var types = evidence["types"]!.Deserialize<Dictionary<string,string>>()!;
            var parsed = tables.Deserialize<Dictionary<string,List<Dictionary<string,object?>>>>()!;
            BridgeBatches.ValidateCoverage(parsed["status"],types.Keys.ToArray(),cuts,true);
            if (tables.Count != types.Count + 1) throw new InvalidDataException("Incomplete table set");
            BridgeEvidence.ValidateRows((string)evidence["identity"]!["Bridge"]!,parsed);
            foreach (var (table, data) in tables)
            {
                if (table == "status") continue;
                var request = types.Single(pair => table.EndsWith(" - "+pair.Value.Replace("CTBeam","ConcTBeam")
                    .Replace("Shear","Shear-Result"),StringComparison.Ordinal)).Key;
                BridgeBatches.ValidateCoverage(parsed[table],[request],cuts,false);
                int row = 0;
                foreach (var item in data!.AsArray())
                {
                    row++;
                    var r = item!;
                    void Add(string field,string suffix,params string[] associated)
                    {
                        var key = new Location(table, request, Text(r,"Station"),Text(r,"Location"),Text(r,"Girder"),
                            Text(r,"GirderPart"), Text(r,"Point"),field);
                        var set = Text(r,"DSet"+suffix);
                        var combo = Text(r,"Combo"+suffix);
                        if (set == "" || combo == "") throw new InvalidDataException($"Missing control {table} row {row}");
                        var rec = new Record(batch,batch==0?"reference/results.json":$"batch-{batch}/results.json",row,set,combo,Text(r,"Step"),Value(r,field),
                            associated.ToDictionary(x=>x,x=>Value(r,x)));
                        if (!groups.TryGetValue(key,out var entries)) groups[key] = entries = new();
                        entries.Add(rec);
                    }
                    if (table.EndsWith("Flexure",StringComparison.Ordinal))
                    {
                        Add("DemandMax","Max","ResistPos");
                        Add("DemandMin","Min","ResistNeg");
                    }
                    else if (table.EndsWith("Stress",StringComparison.Ordinal))
                    {
                        Add("StressMax","Max");
                        Add("StressMin","Min");
                    }
                    else if (Text(r,"CtrlDCRatio") == "Yes") Add("DCRatio","","Vu","Mu","Nu","Vr");
                }
            }
        }
        return groups;
    }

    internal static Record[] Controls(string field, List<Record>? candidates)
    {
        if (candidates == null || candidates.Count == 0) return [];
        var target = field.EndsWith("Min",StringComparison.Ordinal) ? candidates.Min(x=>x.Value) : candidates.Max(x=>x.Value);
        // One trace per distinct controller. Keep repeated service assignments in the batch files.
        return candidates.Where(x=>x.Value == target).DistinctBy(x=>(x.Set,x.Combo,x.Step,JsonSerializer.Serialize(x.Associated))).ToArray();
    }

    internal static string Classify(Record[] expected,Record[] actual)
    {
        if (expected.Length==0 || actual.Length==0) return "unverified";
        if (expected[0].Value!=actual[0].Value) return "provisional_value_difference";
        bool included=expected.All(a=>actual.Any(b=>
            a.Value==b.Value && (a.Combo,a.Set,a.Step)==(b.Combo,b.Set,b.Step) &&
            a.Associated.Count==b.Associated.Count &&
            a.Associated.All(p=>b.Associated.TryGetValue(p.Key,out var n) && n==p.Value)));
        if (!included) return "provisional_control_difference";
        return expected.Length==actual.Length ? "provisional_equal" : "provisional_additional_ties";
    }

    internal static void Run(string id, string reference, string destination)
    {
        var job = BridgeJob.Get(id);
        var manifest = JsonNode.Parse(File.ReadAllBytes(Path.Combine(reference,"reference.json")))!;
        if ((bool?)job["coverage_verified"] != true || (bool?)job["active"] != false || (string?)manifest["job_id"] != id ||
            (string?)manifest["state"] != "available" || !JsonNode.DeepEquals(manifest["files"],job["evidence"]!["files"]))
            throw new InvalidDataException("Unverified reference or job");
        var source = job["evidence"]!;
        string referenceFile=Path.Combine(reference,"results.json");
        void Verify(string file, JsonNode? expected)
        {
            if (expected == null || BridgeEvidence.Hash(file) != (string?)expected)
                throw new InvalidDataException("Unverified or changed comparison input");
        }
        Verify(referenceFile,manifest["results_sha256"]);
        foreach(var batch in job["batches"]!.AsArray())
            Verify(Path.Combine((string)job["directory"]!,(string)batch!["results"]!),batch["verification"]?["results_sha256"]);
        var original = Read([(0,referenceFile)],source);
        var split = Read(job["batches"]!.AsArray().Select(x=>((int)x!["batch"]!,Path.Combine((string)job["directory"]!,(string)x["results"]!))),source);
        var differences = new List<Difference>();
        foreach (var key in original.Keys.Union(split.Keys))
        {
            var expected = Controls(key.Field,original.GetValueOrDefault(key));
            var actual = Controls(key.Field,split.GetValueOrDefault(key));
            bool missing = expected.Length == 0 || actual.Length == 0;
            differences.Add(new(key,expected,actual,missing ? null : actual[0].Value - expected[0].Value,
                Classify(expected,actual)));
        }
        Directory.CreateDirectory(destination);
        var counts = differences.GroupBy(x=>x.Status).ToDictionary(g=>g.Key,g=>g.Count());
        if (differences.Count==0) throw new InvalidDataException("No comparable rows");
        var summary=new {
            schema_version=1, job_id=id, source=source["identity"], counts, combined_report=false,
            reference_seconds=manifest["elapsed_seconds"], reference_sha256=manifest["results_sha256"],
            source_files=source["files"], cuts=source["cuts"],
            batches=job["batches"]!.AsArray().Select(b=>new { batch=b!["batch"], assignments=b["assignments"],
                combinations=b["combinations"], sha256=b["verification"]!["results_sha256"] }),
            quantities=differences.GroupBy(d=>d.Key.Field).Select(g=>new { field=g.Key,
                max_absolute_delta=g.Max(d=>d.Delta is double value ? Math.Abs(value) : (double?)null),missing=g.Count(d=>!d.Delta.HasValue),
                outcomes=g.GroupBy(d=>d.Status).ToDictionary(x=>x.Key,x=>x.Count()) })
        };
        BridgeJob.Atomic(Path.Combine(destination,"matrix.json"),JsonSerializer.Serialize(summary,new JsonSerializerOptions { WriteIndented=true }));
        var report = new { schema_version = 1, job_id = id, source = source["identity"], counts, combined_report = false,
            policy = "Diagnostic only. Exact displayed values and control identities. No published equivalence tolerance.", differences };
        BridgeJob.Atomic(Path.Combine(destination,"diagnostics.json"),JsonSerializer.Serialize(report));
        static string Escape(string s)
        {
            if (s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') s = "'" + s;
            return "\"" + s.Replace("\"","\"\"") + "\"";
        }
        using var writer = new StreamWriter(Path.Combine(destination,"diagnostics.csv"),false,new UTF8Encoding(true));
        writer.WriteLine("Units,Table,Request,Station,Side,Girder,Part,Point,Field,Status,Delta,Source,File,Batch,Row,Set,Combo,Step,Value,Associated");
        foreach (var d in differences)
        foreach (var x in d.Reference.Concat(d.Partitioned))
        {
            var k=d.Key;
            string[] text = [(string)source["identity"]!["Units"]!,k.Table,k.Request,k.Station,k.Side,k.Girder,k.Part,k.Point,k.Field,d.Status];
            writer.WriteLine(string.Join(",",text.Select(Escape)) + FormattableString.Invariant($",{d.Delta:R},{(x.Batch==0?"reference":"batch")},{Escape(x.File)},{x.Batch},{x.Row},{Escape(x.Set)},{Escape(x.Combo)},{Escape(x.Step)},{x.Value:R},{Escape(JsonSerializer.Serialize(x.Associated))}"));
        }
        Console.WriteLine(JsonSerializer.Serialize(counts));
    }
}
