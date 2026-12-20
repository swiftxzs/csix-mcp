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
    internal static double Value(JsonNode row, string key) =>
        double.TryParse(Text(row,key).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) ? value : throw new InvalidDataException($"Missing or invalid {key}");

    static Dictionary<Location,List<Record>> Read(IEnumerable<(int batch,string file)> files, JsonNode evidence,JsonArray? plan=null)
    {
        var groups = new Dictionary<Location,List<Record>>();
        foreach (var (batch,file) in files)
        {
            var json = JsonNode.Parse(File.ReadAllBytes(file))!;
            if ((int?)json["schema_version"] != 2 || !JsonNode.DeepEquals(json["evidence"]?["source"],evidence))
                throw new InvalidDataException("Different source, units, plan or schema");
            if(batch==0 && json["evidence"]?["reference"]==null)
                throw new InvalidDataException("Expected uninterrupted evidence");
            var assignments=batch==0?evidence["demands"]:plan![batch-1]!["assignments"];
            if (batch!=0 && ((int?)json["evidence"]?["batch"]!=batch ||
                !JsonNode.DeepEquals(assignments,json["evidence"]?["assignments"])))
                throw new InvalidDataException("Batch assignments changed");
            var selected=assignments!.Deserialize<BridgeBatches.Demand[]>()!;
            var graph=evidence["members"]!.Deserialize<BridgeBatches.Member[]>()!;
            var allowed=selected.ToDictionary(d=>(d.Request,d.Set),d=>BridgeBatches.Plan([d],graph,1).Single().Keep);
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
                var shearLocations=new HashSet<(string,string,string)>();
                var flagged=new HashSet<(string,string,string)>();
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
                        if (!allowed.TryGetValue((request,set),out var combos) || !combos.Contains(combo)) throw new InvalidDataException($"Missing control {table} row {row}");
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
                    else
                    {
                        var location=(Text(r,"Station"),Text(r,"Location"),Text(r,"Girder"));
                        shearLocations.Add(location);
                        if (Text(r,"CtrlDCRatio")=="Yes")
                        {
                            flagged.Add(location);
                            Add("DCRatio","","Vu","Mu","Nu","Vr");
                        }
                    }
                }
                if (!flagged.SetEquals(shearLocations)) throw new InvalidDataException("Missing flagged shear control");
            }
        }
        return groups;
    }

    // Compare the same saved design before and after changing only the force display unit.
    // Decimal parsing avoids introducing binary deltas into displayed decimal comparisons.
    internal static decimal Normalize(string number,string field,string units)
    {
        if (!decimal.TryParse(number.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var value))
            throw new InvalidDataException($"Missing or invalid {field}");
        if (units is not ("N_m_C" or "kN_m_C")) throw new InvalidDataException("Unsupported conversion");
        return field switch {
            "DCRatio" or "Station" => value,
            "DemandMax" or "DemandMin" or "ResistPos" or "ResistNeg" or "StressMin" or "StressMax" or
                "Vu" or "Mu" or "Nu" or "Vr" => units=="N_m_C" ? value/1000m : value,
            _ => throw new InvalidDataException("Unrecognized field dimension")
        };
    }

    internal static async Task Units(string id,string destination)
    {
        var job=BridgeJob.Get(id);
        var identity=job["evidence"]!["identity"]!.Deserialize<BridgeEvidence.Identity>()!;
        if ((bool?)job["active"]!=false || (bool?)job["coverage_verified"]!=true || identity.Units!="kN_m_C")
            throw new InvalidDataException("Requires an inactive verified kN_m_C fixture");
        var batch=job["batches"]![0]!;
        string root=(string)job["directory"]!;
        string path=Path.Combine(root,(string)batch["model"]!);
        string result=Path.Combine(root,(string)batch["results"]!);
        if(BridgeEvidence.Hash(path)!=(string?)batch["verification"]!["output_sha256"] ||
           BridgeEvidence.Hash(result)!=(string?)batch["verification"]!["results_sha256"])
            throw new InvalidDataException("Modified output");
        var saved=JsonNode.Parse(File.ReadAllBytes(result))!["tables"]!.AsObject();
        string model=Path.Combine(Directory.CreateTempSubdirectory("csix-units-").FullName,"design.bdb");
        BridgeEvidence.Copy(path,model,BridgeEvidence.Inventory(path));
        using var c=new CsiBridgeCom(ProductConfig.CSiBridge);
        var fields=new List<object>();
        await c.Sta.RunAsync(()=>
        {
            try
            {
                c.Connect("start",visible:false);
                c.Checked("File.OpenFile",new object[]{model});
                if (!string.Equals(c.ModelFile(),model,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected model");
                BridgeEvidence.CheckIdentity(identity,BridgeEvidence.Read(c));
                c.Checked("SetPresentUnits",new object[]{CsiBridgeCom.Units["N_m_C"]});
                if (c.GetPresentUnitsName()!="N_m_C") throw new InvalidDataException("Display units did not change");
                foreach(var (table,values) in saved)
                {
                    if(table=="status") continue;
                    var original=values!.AsArray();
                    var converted=BridgeDemands.Table(c,table);
                    if (converted.Count!=original.Count || original.Count==0) throw new InvalidDataException("Row count changed");
                    string[] names=table.EndsWith("Flexure")?["DemandMax","DemandMin","ResistPos","ResistNeg"]:
                        table.EndsWith("Stress")?["StressMin","StressMax"]:["DCRatio","Vu","Mu","Nu","Vr"];
                    foreach(string field in names)
                    {
                        var delta=new List<decimal>();
                        for(int i=0;i<original.Count;i++)
                        {
                            var row=original[i]!;
                            string Get(string key)=>converted[i].GetValueOrDefault(key)?.ToString()?.Trim()??"";
                            foreach(var key in new[]{"BridgeObj","DesReqName","Location","Girder","GirderPart","Point","DSet","Combo","Step","ComboMax","ComboMin","DSetMax","DSetMin"})
                                if (Text(row,key)!=Get(key)) throw new InvalidDataException($"Different {key} at {table} row {i+1}");
                            if(Normalize(Text(row,"Station"),"Station",identity.Units)!=Normalize(Get("Station"),"Station","N_m_C"))
                                throw new InvalidDataException("Station changed");
                            delta.Add(Math.Abs(Normalize(Text(row,field),field,identity.Units)-Normalize(Get(field),field,"N_m_C")));
                        }
                        fields.Add(new {table,field,rows=delta.Count,display_differences=delta.Count(d=>d!=0),max_absolute_delta=delta.Max()});
                    }
                }
                c.Checked("SetPresentUnits",new object[]{CsiBridgeCom.Units[identity.Units]});
                BridgeEvidence.CheckIdentity(identity,BridgeEvidence.Read(c));
                return true;
            }
            finally { if(c.IsConnected)c.Disconnect(true); }
        });
        Directory.CreateDirectory(destination);
        var report=new {schema_version=1,job_id=id,batch=1,identity,alternate_units="N_m_C",normalized_units="kN_m_C",
            outcome="unverified",basis="provisional displayed values",combined_report=false,fields};
        BridgeJob.Atomic(Path.Combine(destination,"units.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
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

    internal static bool SameSource(JsonNode left,JsonNode right)
    {
        // Scratch roots differ. Every other field, including the complete hash inventory,
        // cuts, ordered demands, units and combination graph, must agree.
        JsonNode Normalize(JsonNode node)
        {
            var copy=node.DeepClone().AsObject();
            copy.Remove("source_file");
            return copy;
        }
        return JsonNode.DeepEquals(Normalize(left),Normalize(right));
    }

    internal static JsonNode ReferenceSource(JsonNode manifest,JsonNode source,string reference)
    {
        var original=BridgeJob.Get((string)manifest["job_id"]!);
        var expected=original["evidence"]!;
        if ((int?)manifest["schema_version"]!=1 || (string?)manifest["state"]!="available" ||
            (bool?)original["active"]!=false || (bool?)original["coverage_verified"]!=true ||
            !SameSource(expected,source) || !JsonNode.DeepEquals(manifest["files"],expected["files"]) ||
            !JsonNode.DeepEquals(manifest["identity"],expected["identity"]) ||
            BridgeEvidence.Hash(Path.Combine(reference,"results.json"))!=(string?)manifest["results_sha256"])
            throw new InvalidDataException("Unverified reference, changed results or different inputs");
        return expected;
    }

    internal static void Run(string id, string reference, string destination)
    {
        var job = BridgeJob.Get(id);
        var manifest = JsonNode.Parse(File.ReadAllBytes(Path.Combine(reference,"reference.json")))!;
        if ((bool?)job["coverage_verified"] != true || (bool?)job["active"] != false ||
            (string?)manifest["state"] != "available" || !JsonNode.DeepEquals(manifest["files"],job["evidence"]!["files"]))
            throw new InvalidDataException("Unverified reference or job");
        var source = job["evidence"]!;
        string referenceFile=Path.Combine(reference,"results.json");
        void Verify(string file, JsonNode? expected)
        {
            if (expected == null || BridgeEvidence.Hash(file) != (string?)expected)
                throw new InvalidDataException("Unverified or changed comparison input");
        }
        var referenceSource=ReferenceSource(manifest,source,reference);
        foreach(var batch in job["batches"]!.AsArray())
            Verify(Path.Combine((string)job["directory"]!,(string)batch!["results"]!),batch["verification"]?["results_sha256"]);
        var original = Read([(0,referenceFile)],referenceSource);
        var split = Read(job["batches"]!.AsArray().Select(x=>((int)x!["batch"]!,Path.Combine((string)job["directory"]!,(string)x["results"]!))),source,job["batches"]!.AsArray());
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
        var assignments=source["demands"]!.Deserialize<BridgeBatches.Demand[]>()!;
        var members=source["members"]!.Deserialize<BridgeBatches.Member[]>()!;
        var batches=job["batches"]!.AsArray();
        if (batches.Count<2) throw new InvalidDataException("Expected a genuine split");
        int maxSets=assignments.GroupBy(d=>d.Request).Max(g=>g.Count());
        int size=new[]{1,2,4,8}.Single(n=>(maxSets+n-1)/n==batches.Count);
        bool Matches(BridgeBatches.Demand[] demands)
        {
            var plan=BridgeBatches.Plan(demands,members,size);
            return plan.Length==batches.Count && plan.Select((part,i)=>
                part.Demands.SequenceEqual(batches[i]!["assignments"]!.Deserialize<BridgeBatches.Demand[]>()!) &&
                part.Keep.SetEquals(batches[i]!["combinations"]!.Deserialize<string[]>()!)).All(ok=>ok);
        }
        string order=Matches(assignments)?"original":Matches(assignments.Reverse().ToArray())?"reverse":
            throw new InvalidDataException("Unrecognized assignment order or combination membership");
        var summary=new {
            schema_version=1, job_id=id,
            outcome="unverified", comparison_basis="provisional_exact_displayed", absolute_tolerance=0, relative_tolerance=0,
            reference_job_id=manifest["job_id"],partition_size=size,order,source=source["identity"], counts, combined_report=false,
            reference_seconds=manifest["elapsed_seconds"], reference_sha256=manifest["results_sha256"],
            source_files=source["files"], cuts=source["cuts"],
            batches=job["batches"]!.AsArray().Select(b=>new { batch=b!["batch"], assignments=b["assignments"],
                combinations=b["combinations"], sha256=b["verification"]!["results_sha256"] }),
            referenced_cases=members.Select(m=>m.Child).Except(members.Select(m=>m.Parent),StringComparer.OrdinalIgnoreCase).Count(),
            combinations=members.Select(m=>m.Parent).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            assignments=assignments.Length,
            nested_references=members.Count(m=>members.Any(n=>n.Parent==m.Child)),
            repeated_assignments=batches.Sum(b=>b!["assignments"]!.AsArray().Count)-assignments.Length,
            quantities=differences.GroupBy(d=>d.Key.Field).Select(g=>new { field=g.Key,
                max_absolute_delta=g.Max(d=>d.Delta is double value ? Math.Abs(value) : (double?)null),missing=g.Count(d=>!d.Delta.HasValue),
                outcomes=g.GroupBy(d=>d.Status).ToDictionary(x=>x.Key,x=>x.Count()) })
        };
        string controls=Path.Combine(destination,"observations.csv");
        using (var csv=new StreamWriter(controls,false,new UTF8Encoding(true)))
        {
            csv.NewLine="\n";
            csv.WriteLine("Request,Station,Side,Girder,Part,Point,Field,Reference,Partitioned,Delta,Outcome,Diagnostic,ReferenceControls,BatchControls");
            string Trace(Record[] rows)=>Escape(string.Join(" | ",rows.Select(r=>
                ($"b{r.Batch}:r{r.Row} {r.Set} {r.Combo} {r.Step} ".TrimEnd()+" "+
                 string.Join(" ",r.Associated.Select(p=>FormattableString.Invariant($"{p.Key}={p.Value:R}")))).TrimEnd())));
            foreach(var d in differences)
            {
                var k=d.Key;
                string[] key=[k.Request,k.Station,k.Side,k.Girder,k.Part,k.Point,k.Field];
                csv.WriteLine(string.Join(",",key.Select(Escape))+FormattableString.Invariant(
                    $",{d.Reference.FirstOrDefault()?.Value:R},{d.Partitioned.FirstOrDefault()?.Value:R},{d.Delta:R},unverified,{d.Status},{Trace(d.Reference)},{Trace(d.Partitioned)}"));
            }
        }
        var output=JsonSerializer.SerializeToNode(summary)!;
        output["observations_sha256"]=BridgeEvidence.Hash(controls);
        BridgeJob.Atomic(Path.Combine(destination,"matrix.json"),output.ToJsonString(new JsonSerializerOptions { WriteIndented=true }));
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
