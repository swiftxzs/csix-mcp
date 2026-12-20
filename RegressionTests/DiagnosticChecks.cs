using CSiBridge.Mcp;
using System.Text.Json;
using System.Text.Json.Nodes;
using TextFieldParser = Microsoft.VisualBasic.FileIO.TextFieldParser;

internal static class DiagnosticChecks
{
    static void Check(bool ok,string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or CsiError or IOException or ArgumentException) { return; }
        throw new Exception("Invalid diagnostic evidence accepted");
    }

    internal static void Run(string dir)
    {
        string home=Path.Combine(dir,"diagnostic-jobs");
        const string request="=SUM(A1,A2)";
        BridgeBatches.Demand[] demands=[new(request,"set","combo"),new(request,"other","combo")];
        BridgeBatches.Member[] members=[new("combo","DEAD","Case","1","Linear")];
        var parts=BridgeBatches.Plan(demands,members,1);
        var evidence=new {
            identity=new BridgeEvidence.Identity("B","27","test","kN_m_C"), demands,members,
            cuts=new[]{new BridgeBatches.Cut("0","After")},
            types=new Dictionary<string,string>{{request,"CBox2Flexure"}}
        };
        string Make(bool partial=false,bool wrongUnits=false,bool missing=false)
        {
            using var job=new BridgeJob(evidence,parts,home);
            Reject(()=>BridgeDiagnostics.Export(job.Id,home));
            for(int i=0;i<(partial?1:2);i++)
            {
                var source=JsonSerializer.SerializeToNode(evidence)!;
                if (wrongUnits) source["identity"]!["Units"]="N_m_C";
                string set=parts[i].Demands.Single().Set;
                var tables=new Dictionary<string,object>{
                    ["status"]=new[]{new{DesReqName=request,Station="0",Location="After",Status="0"}},
                    ["Test - CBox2Flexure"]=missing?Array.Empty<object>():new object[]{
                        new{DesReqName=request,BridgeObj="B",Station="0",Location="After",Girder="G",
                            DSetMax=set,ComboMax="combo",DSetMin=set,ComboMin="combo",
                            DemandMax="2,5",DemandMin="-4",ResistPos="9",ResistNeg="0"}}
                };
                var folder=Directory.CreateDirectory(Path.Combine(job.Root,$"batch-{i+1}")).FullName;
                var path=Path.Combine(folder,"results.json");
                File.WriteAllText(path,JsonSerializer.Serialize(new {schema_version=2,
                    evidence=new {source,batch=i+1,assignments=parts[i].Demands},tables}));
                job.Step(i,"verified","read",verified:new{results_sha256=BridgeEvidence.Hash(path),output_sha256=new string('A',64)});
            }
            if (partial) job.Fail(new OperationCanceledException(),false,true);
            else job.Complete();
            return job.Id;
        }
        foreach(bool partial in new[]{false,true})
        {
            string id=Make(partial);
            JsonNode Query(JsonObject args) => JsonSerializer.SerializeToNode(BridgeDiagnostics.Envelope(id,args,home))!;
            Reject(()=>Query(new()));
            Reject(()=>Query(new(){["batch"]=partial?2:3}));
            Reject(()=>Query(new(){["batch"]=1,["limit"]=101}));
            Reject(()=>Query(new(){["batch"]=1,["field"]="ratio"}));
            var page=Query(new(){["batch"]=1,["limit"]=1});
            Check((int?)page["next_cursor"]==1 && (int?)page["total"]==2 && (bool?)page["combined_report"]==false &&
                (bool?)page["job_coverage_verified"]==!partial, "Envelope page or scope");
            var filtered=Query(new(){["batch"]=1,["field"]="DemandMin",["station"]="0",["girder"]="G",["side"]="After"});
            var first=filtered["controls"]![0]!;
            Check((int?)filtered["total"]==1 && (double?)first["Value"]==-4 && (double?)first["Associated"]!["ResistNeg"]==0 &&
                (int?)first["Sources"]![0]!["Batch"]==1 && (int?)Query(new(){["batch"]=1,["station"]="123"})["total"]==0,
                "Envelope filters and source");
            var result=JsonSerializer.SerializeToNode(BridgeDiagnostics.Export(id,home))!;
            var report=JsonNode.Parse(File.ReadAllBytes((string)result["json"]!))!;
            Check((bool?)report["combined_report"]==false && (bool?)report["coverage_verified"]==!partial &&
                report["missing_assignments"]!.AsArray().Count==(partial?1:0),"Diagnostic scope");
            var controls=report["controls"]!.AsArray();
            var reasons=report["withholding_reasons"]!.AsArray().Select(x=>x!.ToString()).ToArray();
            Check(reasons.Contains("unverified_bridge_precision") && reasons.Contains("unverified_governing_rules")
                && reasons.Contains("incomplete_coverage")==partial,"Incorrect reporting restrictions");
            Check(controls.Count==(partial?2:4),"Unexpected control count");
            var min=controls.First(c=>(string?)c!["Location"]!["Field"]=="DemandMin")!;
            Check((double)min["Value"]! == -4 && (double)min["Associated"]!["ResistNeg"]! == 0 &&
                (int)min["Sources"]![0]!["Row"]! == 1,"Concurrent zero resistance and sign");
            using var csv=new TextFieldParser((string)result["csv"]!);
            csv.SetDelimiters(",");
            var header=csv.ReadFields()!;
            int count=0;
            while(!csv.EndOfData)
            {
                var cells=csv.ReadFields()!;
                Check(cells.Length==header.Length && cells[10]=="'"+request && cells[2]=="provisional" &&
                    cells[20] is "2.5" or "-4","Unsafe or inconsistent CSV");
                count++;
            }
            Check(count==controls.Count,"Incomplete CSV");
            File.AppendAllText(Path.Combine(home,id,"batch-1","results.json")," ");
            Reject(()=>BridgeDiagnostics.Export(id,home));
            Reject(()=>Query(new(){["batch"]=1}));
        }
        Reject(()=>BridgeDiagnostics.Export(Make(wrongUnits:true),home));
        Reject(()=>BridgeDiagnostics.Export(Make(missing:true),home));
        var batches=JsonNode.Parse("""[{"model":"a","verification":{"results_sha256":"x","output_sha256":"y"}},{"model":"b","verification":{"results_sha256":"z","output_sha256":"w"}}]""")!.AsArray();
        BridgeControls.Location key=new("T","R","0","After","G","","Top","StressMax");
        BridgeControls.Record row=new(1,"a",1,"service","A","",3,new());
        var tied=BridgeDiagnostics.PerBatch(key,[row,row with {Batch=2},row with {Combo="B"},row with {Batch=2,Combo="B"}],batches).ToArray();
        Check(tied.Length==2 && tied.All(c=>c.Ties==2 && c.Sources.Length==2),"Duplicate service traces or lost ties");
        var summary=JsonSerializer.SerializeToNode(NativeEvidence.RequestSummary("B",["R","S","T"],[4,4,1],
            [new(){["BridgeObj"]="Other",["DesReqName"]="R",["Status"]="0"},
             new(){["BridgeObj"]="B",["DesReqName"]="R",["Status"]="2",["Message"]="missing input"}],null))!;
        Check((string?)summary[0]!["result_state"]=="station_issues" &&
            (int?)summary[0]!["station_issues"]![0]!["source_row"]==2 &&
            (string?)summary[1]!["result_state"]=="no_visible_rows" &&
            (string?)summary[2]!["result_state"]=="request_incomplete","Native bridge status mapping");
        Console.WriteLine("Bridge diagnostic exports, request status and envelope queries passed.");
    }
}
