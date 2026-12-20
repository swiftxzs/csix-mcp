using CSiBridge.Mcp;
using System.Diagnostics;
using System.Globalization;
using TextFieldParser = Microsoft.VisualBasic.FileIO.TextFieldParser;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ReleaseEvidence
{
    static readonly string[] Products=["csibridge","sap2000","etabs"];
    internal static void Inventory(string destination)
    {
        var rows=new List<object>();
        foreach(var product in Products)
        {
            var cfg=ProductConfig.Resolve(product);
            using var c=new CsiBridgeCom(cfg);
            var build=FileVersionInfo.GetVersionInfo(Path.Combine(c.InstallDir,cfg.ProcessName+".exe")).FileVersion;
            string[] Names(string folder,string extension)=>Directory.EnumerateFiles(Path.Combine(c.InstallDir,folder),
                "*"+extension,SearchOption.AllDirectories).Select(f=>Path.GetRelativePath(c.InstallDir,f).Replace((char)92,'/'))
                .Order(StringComparer.Ordinal).ToArray();
            rows.Add(new {product,build,models=Names("Verification/Analysis Examples",cfg.FileExt),
                documents=Names("Manuals/Verification/Analysis",".pdf")});
        }
        Directory.CreateDirectory(destination);
        BridgeJob.Atomic(Path.Combine(destination,"inventory.json"),JsonSerializer.Serialize(new {schema_version=1,products=rows},
            new JsonSerializerOptions { WriteIndented=true }));
    }

    static void Require(bool value,string detail)
    {
        if(!value) throw new InvalidDataException(detail);
    }

    internal static void RecordFailure(string folder,string destination)
    {
        var manifest=JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder,"reference.json")))!;
        string id=(string)manifest["job_id"]!;
        var job=BridgeJob.Get(id);
        var source=job["evidence"]!;
        Require((int?)manifest["schema_version"]==1 && (string?)manifest["state"]=="unverified" &&
            (bool?)job["active"]==false && (bool?)job["coverage_verified"]==true &&
            JsonNode.DeepEquals(manifest["identity"],source["identity"]) && JsonNode.DeepEquals(manifest["files"],source["files"]),
            "Expected an unsuccessful uninterrupted run paired with a verified split");
        var graph=source["members"]!.Deserialize<BridgeBatches.Member[]>()!;
        var demands=source["demands"]!.Deserialize<BridgeBatches.Demand[]>()!;
        var batches=job["batches"]!.AsArray();
        int max=demands.GroupBy(d=>d.Request).Max(g=>g.Count());
        int size=new[]{1,2,4,8}.Single(n=>(max+n-1)/n==batches.Count);
        double seconds=(double)manifest["elapsed_seconds"]!;
        int limit=(int)manifest["timeout_seconds"]!;
        string reason=(string?)manifest["failure"]??(seconds>=limit?"timeout":"no verified output");
        var record=new {schema_version=1,job_id=id,source=source["identity"],source_files=source["files"],
            outcome="unverified",combined_report=false,partition_size=size,reference_seconds=seconds,timeout_seconds=limit,
            failure=reason,assignments=demands.Length,combinations=graph.Select(m=>m.Parent).Distinct().Count(),
            referenced_cases=graph.Select(m=>m.Child).Except(graph.Select(m=>m.Parent)).Count(),
            batches=batches.Select(b=>new {batch=b!["batch"],assignments=b["assignments"],combinations=b["combinations"],
                seconds=b["verification"]!["seconds"],sha256=b["verification"]!["results_sha256"]})};
        BridgeJob.Atomic(destination,JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true}));
    }

    internal static void Validate(string root)
    {
        JsonNode Read(string name)=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(root,name)))!;
        var inventory=Read("inventory.json");
        var baseline=Read("reference-index.json");
        Require((int?)baseline["schema_version"]==1 && (int?)inventory["schema_version"]==1 &&
            baseline["fixtures"]!.AsArray().Count==6,"Unexpected inventory or reference schema");
        int matches=0,derived=0;
        foreach(string key in Products)
        {
            var product=inventory["products"]!.AsArray().Single(x=>(string?)x!["product"]==key)!;
            string build=(string)product["build"]!;
            string[] names=key=="etabs"?["Example 01","Example 02"]:["Example 1-001","Example 1-005a"];
            foreach(var name in names)
            {
                string dir=Path.Combine(key,build,name,"rev0");
                var data=Read(Path.Combine(dir,"comparison.json"));
                Require((int?)data["schema_version"]==1 && (string?)data["product"]==key && (string?)data["build"]==build &&
                    (string?)data["example"]==name && (int?)data["revision"]==0 &&
                    data["settings"]?["solver_options"]!=null && data["settings"]?["input_units"]!=null &&
                    product["models"]!.AsArray().Any(n=>(string?)n==(string?)data["fixture"]) &&
                    product["documents"]!.AsArray().Any(n=>string.Equals((string?)n,"Manuals/Verification/Analysis/"+data["manual"],StringComparison.OrdinalIgnoreCase)) &&
                    File.Exists(Path.Combine(root,dir,"comparison.md")), "Incomplete source evidence for "+dir);
                var spec=baseline["fixtures"]!.AsArray().Single(f=>(string?)f!["product"]==key && (string?)f["example"]==name)!;
                foreach(string property in new[]{"build","manual","revision","document_sha256","model_sha256"})
                    Require(JsonNode.DeepEquals(data[property],spec[property]),"Source changed. Review "+dir);
                var references=spec["reference"]!.AsArray();
                var current=data["checks"]!.AsArray();
                Require(current.Count==references.Count,"Missing published checks");
                for(int i=0;i<references.Count;i++)
                    foreach(var field in references[i]!.AsObject())
                        Require(JsonNode.DeepEquals(current[i]![field.Key],field.Value),"Changed target "+field.Key+" in "+dir);
                var checks=data["checks"]!.Deserialize<PublishedChecks.Check[]>()!;
                int count=key=="etabs"?(name=="Example 02"?10:20):(name.EndsWith("005a")?2:7);
                Require(checks.Length==count && checks.DistinctBy(c=>(c.Case,c.Object,c.Station,c.Field)).Count()==count,"Missing or duplicate checks in "+dir);
                foreach(var check in checks)
                {
                    Require(check.Page>0 && check.Units.Length>0 && check.Actual.HasValue &&
                        check.Error==Math.Abs(check.Expected-check.Actual.Value) && check.RelativeTolerance==0,
                        "Invalid evidence in "+dir);
                    if(check.Field=="Derived eigenvalue")
                    {
                        var period=checks.Single(c=>c.Object==check.Object && c.Field=="Period");
                        double Lambda(double seconds)=>Math.Pow(2*Math.PI/seconds,2);
                        Require(check.Outcome=="provisional" && check.Actual>=Lambda(period.Expected+period.AbsoluteTolerance) &&
                            check.Actual<=Lambda(period.Expected-period.AbsoluteTolerance),"Unverified derived value");
                        derived++;
                    }
                    else
                    {
                        int digits=key!="etabs"?(name.EndsWith("005a")?3:5):name=="Example 01"?2:
                            check.Field switch { "Period"=>4,"M3"=>0,"U2"=>3,_=>throw new InvalidDataException("Unknown quantity") };
                        var verified=PublishedChecks.Compare(check.Case,check.Object,check.Station,check.Field,check.Units,
                            check.Expected,check.Actual,digits,check.Page);
                        Require(verified==check && check.Outcome=="matched","Published baseline mismatch in "+dir);
                        matches++;
                    }
                }
                if(name=="Example 02")
                    foreach(string setting in new[]{"GetDampConstant","GetLoads","GetModalComb","GetDirComb","GetModalCase","mode_matching"})
                        Require(data["settings"]![setting]!=null,"Missing spectrum or mode configuration");
            }
        }
        Console.WriteLine($"Published observations {matches}, provisional derived eigenvalues {derived}");
        ValidateBridges(root);
    }

    static void ValidateBridges(string root)
    {
        var observations=new Dictionary<string,Dictionary<string,string>>();
        var sizes=new HashSet<int>();
        var measuredSizes=new HashSet<int>();
        var files=Directory.GetFiles(root,"bridge-*.json");
        var audit=JsonNode.Parse(File.ReadAllBytes(Path.Combine(root,"control-audit.json")))!;
        var runs=audit["runs"]!.AsArray();
        Require((int?)audit["schema_version"]==1 && (bool?)audit["combined_report"]==false &&
            (string?)audit["basis"]=="provisional_exact_displayed_decimal" && runs.Count==10,
            "Invalid independent control audit");
        var entries=files.Select(path=>JsonNode.Parse(File.ReadAllBytes(path))!).ToList();
        foreach(var entry in entries)
        {
            int size=(int)entry["partition_size"]!;
            sizes.Add(size);
            var batches=entry["batches"]!.AsArray();
            if (entry["failure"]!=null)
            {
                Require((int?)entry["schema_version"]==1 && (bool?)entry["combined_report"]==false &&
                    (string?)entry["outcome"]=="unverified" && entry["counts"]==null && entry["quantities"]==null &&
                    (double?)entry["reference_seconds"]>0 && !string.IsNullOrWhiteSpace((string?)entry["failure"]) &&
                    batches.Count>1 && batches.All(b=>b!["seconds"]!=null && b["assignments"]!.AsArray().Count>0),
                    "Missing failed reference evidence or unexpected numerical verdict");
                Console.WriteLine($"Unverified reference {entry["job_id"]} - {entry["failure"]}");
                continue;
            }
            Require((int?)entry["schema_version"]==1 && (bool?)entry["combined_report"]==false &&
                (string?)entry["outcome"]=="unverified" && (string?)entry["comparison_basis"]=="provisional_exact_displayed" &&
                (int?)entry["absolute_tolerance"]==0 && (int?)entry["relative_tolerance"]==0 &&
                batches.Count>=2 && batches.All(b=>b!["assignments"]!.AsArray().Count>0 &&
                    b["assignments"]!.AsArray().GroupBy(a=>(string)a!["Request"]!).All(g=>g.Count()<=size)),
                "Invalid bridge scope or policy");
            measuredSizes.Add(size);
            Require(entry["source"]?["Units"]?.ToString()=="kN_m_C" && entry["source_files"]!.AsArray().Count>1 &&
                entry["reference_sha256"]?.ToString().Length==64 && entry["cuts"]!.AsArray().Count==8 &&
                (string?)entry["order"] is "original" or "reverse","Missing reference provenance");
            var csv=Path.ChangeExtension(files[entries.IndexOf(entry)],".csv");
            var replay=runs.Single(r=>(string?)r!["matrix"]==Path.GetFileNameWithoutExtension(csv))!;
            var hashes=entry["batches"]!.AsArray().Select(b=>(string)b!["sha256"]!)
                .Prepend((string)entry["reference_sha256"]!);
            Require(JsonNode.DeepEquals(replay["native_sha256"],JsonSerializer.SerializeToNode(hashes)) &&
                JsonNode.DeepEquals(replay["counts"],entry["counts"]) && (int?)replay["traces"]>0,
                "Independent replay differs from bridge evidence");
            Require(BridgeEvidence.Hash(csv)==(string?)entry["observations_sha256"],"Observation checksum mismatch");
            using var parser=new TextFieldParser(csv);
            parser.SetDelimiters(",");
            Require(parser.ReadFields()?.Length==14,"Invalid observations header");
            var observed=new Dictionary<string,Dictionary<string,int>>();
            var maxima=new Dictionary<string,double>();
            var traces=new Dictionary<string,string>();
            observations.Add((string)entry["job_id"]!,traces);
            while(!parser.EndOfData)
            {
                var row=parser.ReadFields()!;
                Require(row.Length==14 && row[10]=="unverified","Invalid observation");
                // Assignment order can change batch numbers and the order of tied controllers.
                var controls=row[13].Split(" | ").Select(trace=>
                    System.Text.RegularExpressions.Regex.Replace(trace.TrimEnd(),@"^b[0-9]+:r[0-9]+ ","")).Order(StringComparer.Ordinal);
                Require(traces.TryAdd(JsonSerializer.Serialize(row[..7]),JsonSerializer.Serialize(row[7..13].Concat(controls))),
                    "Duplicate observation or unsupported verdict");
                string field=row[6],status=row[11];
                if(status!="unverified")
                {
                    double Number(int index)=>double.Parse(row[index],NumberStyles.Float,CultureInfo.InvariantCulture);
                    double delta=Number(9);
                    Require(double.IsFinite(delta) && delta==Number(8)-Number(7) &&
                        (delta!=0)==(status=="provisional_value_difference") && row[12].Length>0 && row[13].Length>0,
                        "Invalid diagnostic delta or missing controller");
                    maxima[field]=Math.Max(maxima.GetValueOrDefault(field),Math.Abs(delta));
                }
                if(!observed.TryGetValue(field,out var group)) observed[field]=group=new();
                group[status]=group.GetValueOrDefault(status)+1;
            }
            var fields=entry["quantities"]!.AsArray();
            Require(observed.Count==fields.Count,"Incomplete observation set");
            Require(fields.Select(f=>(string)f!["field"]!).Order().SequenceEqual(new[]{"DCRatio","DemandMax","DemandMin","StressMax","StressMin"}.Order()),"Incomplete bridge controls");
            var totals=new Dictionary<string,int>();
            foreach(var f in fields)
            {
                var outcomes=f!["outcomes"]!.AsObject();
                string field=(string)f["field"]!;
                Require(JsonNode.DeepEquals(outcomes,JsonSerializer.SerializeToNode(observed[field])) &&
                    (double?)f["max_absolute_delta"]==(maxima.TryGetValue(field,out var max)?max:null),
                    "Observations disagree with field summary");
                Require(outcomes.Count>0 && (int?)f["missing"]==((int?)outcomes["unverified"]??0),"Missing field outcomes");
                foreach(var (status,n) in outcomes)
                {
                    Require((int)n!>0 && status is "unverified" or "provisional_equal" or "provisional_additional_ties" or
                        "provisional_value_difference" or "provisional_control_difference","Invalid bridge outcome");
                    totals[status]=totals.GetValueOrDefault(status)+(int)n!;
                }
            }
            Require(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(totals),entry["counts"]),"Incorrect bridge totals");
            if((string?)entry["order"]=="reverse" || (string?)entry["reference_job_id"]!=(string?)entry["job_id"])
            {
                var original=entries.Single(x=>(string?)x["job_id"]==(string?)entry["reference_job_id"]);
                Require((string?)original["order"]=="original" &&
                    JsonNode.DeepEquals(original["source_files"],entry["source_files"]) &&
                    JsonNode.DeepEquals(original["reference_sha256"],entry["reference_sha256"]) &&
                    JsonNode.DeepEquals(original["source"],entry["source"]),"Changed paired reference");
            }
        }
        // Compare identical input and reference hashes across both box partition sizes.
        var split=entries.Single(e=>(string?)e["order"]=="original" &&
            (string?)e["reference_job_id"]!=(string?)e["job_id"] &&
            e["batches"]![0]!["assignments"]!.ToJsonString().Contains("MultiCell"));
        var baseline=observations[(string)split["reference_job_id"]!];
        var separated=observations[(string)split["job_id"]!];
        Require(baseline.Count==480 && separated.Count==baseline.Count,"Incomplete paired box controls");
        int recovered=0;
        foreach(var (location,before) in baseline)
        {
            var original=JsonSerializer.Deserialize<string[]>(before)!;
            var after=JsonSerializer.Deserialize<string[]>(separated[location])!;
            Require(original.Take(4).SequenceEqual(after.Take(4)) && original[5]==after[5],
                "Paired box value or reference changed");
            if (original[4]!="provisional_control_difference")
            {
                Require(original[4]==after[4],"Unexpected change in box control classification");
                continue;
            }
            var key=JsonSerializer.Deserialize<string[]>(location)!;
            Require(key[1] is "6" or "12" or "18" && key[2]=="Before" && key[6]=="DemandMin" &&
                after[4]=="provisional_additional_ties" && after.Skip(6).Count()==3 &&
                after.Skip(6).Contains(System.Text.RegularExpressions.Regex.Replace(original[5],@"^b0:r[0-9]+ ","")),
                "Uninterrupted flexure controller missing from split batch ties");
            recovered++;
        }
        Require(recovered==12,"Unexpected number of box controller changes");
        Console.WriteLine($"Paired box run recovered {recovered} reference controllers among ties. Equivalence remains unverified.");
        foreach(var entry in entries.Where(e=>(string?)e["order"]=="reverse"))
        {
            var before=observations[(string)entry["reference_job_id"]!];
            var after=observations[(string)entry["job_id"]!];
            int different=before.Keys.Union(after.Keys).Count(k=>before.GetValueOrDefault(k)!=after.GetValueOrDefault(k));
            Console.WriteLine($"Reordered fixture {entry["job_id"]}: {different} changed observations across {before.Count} reference controls");
            Require(different==0,"Reordered fixture differs from baseline. Review individual controls.");
        }
        Require(sizes.SetEquals([1,2,4,8]) && measuredSizes.SetEquals(sizes),"Missing measured partition sizes");
        foreach(var family in new[]{"MultiCell","CTBeam","PCComp"})
        {
            var subset=entries.Where(e=>e["batches"]![0]!["assignments"]!.ToJsonString().Contains(family)).ToList();
            string slug=family switch { "MultiCell"=>"box","CTBeam"=>"tee",_=>"precast" };
            var unit=JsonNode.Parse(File.ReadAllBytes(Path.Combine(root,$"units-{slug}.json")))!;
            var original=subset.Single(e=>(string?)e["job_id"]==(string?)unit["job_id"]);
            var fields=unit["fields"]!.AsArray();
            Require((int?)unit["schema_version"]==1 && JsonNode.DeepEquals(unit["identity"],original["source"]) &&
                (string?)unit["outcome"]=="unverified" && (bool?)unit["combined_report"]==false &&
                (string?)unit["alternate_units"]=="N_m_C" && (string?)unit["normalized_units"]=="kN_m_C" &&
                fields.Count==11 && fields.Select(f=>(string)f!["field"]!).Distinct().Count()==11 &&
                fields.All(f=>(int?)f!["rows"]>0 && (int?)f["display_differences"]>=0 &&
                    (int?)f["display_differences"]<=(int?)f["rows"] && (double?)f["max_absolute_delta"]>=0),
                "Invalid alternate unit evidence for "+family);
            foreach(string key in new[]{"rows","display_differences"})
                Require((int?)audit["unit_checks"]?[slug]?[key]==fields.Sum(f=>(int)f![key]!),
                    "Unit precision audit mismatch");
            Require(subset.Any(e=>(string?)e["order"]=="original" && (int?)e["partition_size"]==(family=="PCComp"?8:1)) &&
                subset.Any(e=>(string?)e["order"]=="reverse"),"Missing production or reordered run for "+family);
        }
        Console.WriteLine($"Checked {entries.Count} bridge records. Combined reporting disabled.");
    }
}
