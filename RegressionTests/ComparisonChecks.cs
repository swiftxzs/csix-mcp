using CSiBridge.Mcp;
using System.Text.Json;
using System.Text.Json.Nodes;
using Row = System.Collections.Generic.Dictionary<string,object?>;

internal static class ComparisonChecks
{
    static void Check(bool ok,string label)
    {
        if (!ok) throw new Exception(label);
    }

    internal static void Run()
    {
        foreach (var (actual,status) in new (double?,string)[]{(null,"unverified"), (double.NaN,"unverified"),
            (.005,"matched"),(.00501,"mismatched"),(-.005,"matched")})
            Check(PublishedChecks.Compare("x","1",0,"P","kip",0,actual,2,1).Outcome==status,"Printed precision");
        Check(PublishedChecks.Compare("x","1",0,"P","kip",100,101,3,1,.01).Outcome=="matched","Relative tolerance");
        Check(StructuralTools.Intersects([-2,0,0],[2,0,0],[-1,0,0,1,1,1]),"Region crossing");
        Check(!StructuralTools.Intersects([-2,-1,0],[2,-1,0],[-1,0,0,1,1,1]),"Region miss");
        Check(StructuralTools.Closest([-1,0,0],[1,0,0],[0,-1,1],[0,1,1]).distance==1,"Skew segments");
        Check(StructuralTools.Closest([0,0,0],[1,0,0],[4,4,0],[4,4,0]).distance==5,"Clamped point");
        Check(StructuralTools.Elevations([("b",1),("a",0),("c",2)],1).Count==2,"No chained floors");
        Check(StructuralTools.Geometry("frame",2,4,3).Count==5 && StructuralTools.Geometry("truss",2,4,3).Count==9,"Planar geometry");
        var lazy=CsiBridgeCom.ViewFromFlat(["A","B"],[1,2,3,4],2);
        Check((int)lazy[1]["B"]! == 4 && lazy.Count==2,"Flat row view");
        var cols=new Row { ["n"]=2, ["A"]=new List<object?>{1,3}, ["B"]=new List<object?>{2,4} };
        Check(JsonSerializer.Serialize(lazy)==JsonSerializer.Serialize(CsiBridgeCom.ViewFromColumns(cols,"n")),"Column projection");
        var history=new WorkflowSuggestions();
        List<ToolBaker.Planned> sequence=[new("get_model_profile",Access.Read,new()),new("query_objects",Access.Read,new())];
        history.Observe(sequence);
        Check(history.Repeated().Count==0,"One observation");
        history.Observe(sequence);
        Check(history.Repeated().Count==1,"Repeated reads");
        sequence[0].args["confirm_execution"]=true;
        history.Observe(sequence);
        history.Observe(sequence);
        Check(history.Repeated().Count==1,"Never suggest confirmations");
        foreach(string product in new[]{"etabs","sap2000","csibridge"})
        {
            string folder=EngineeringReport.Export(product,null,Path.GetTempPath());
            string Read(string ext)=>File.ReadAllText(Path.Combine(folder,"verification."+ext));
            var report=JsonNode.Parse(Read("json"))!;
            var rows=report["rows"]!.AsArray().Select(r=>r!.AsArray().Select(v=>(string)v!).ToArray()).ToArray();
            Check((int?)report["examples"]==2 && rows.Any(row=>row.Contains("matched")),"Report coverage");
            string html=Read("html"),pdf=Read("pdf");
            using(var archive=System.IO.Compression.ZipFile.OpenRead(Path.Combine(folder,"verification.xlsx")))
            using(var sheet=archive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
            {
                var xml=System.Xml.Linq.XDocument.Load(sheet);
                var exported=xml.Descendants().Where(e=>e.Name.LocalName=="row").ToArray();
                Check(exported.Length==rows.Length,"Spreadsheet row count");
                for(int i=0;i<rows.Length;i++)
                {
                    var row=rows[i];
                    Check(exported[i].Elements().Select(c=>c.Value).SequenceEqual(row),"Spreadsheet values");
                    Check(html.Contains("<tr>"+string.Concat(row.Select(x=>"<td>"+System.Net.WebUtility.HtmlEncode(x)+"</td>"))+"</tr>"),"HTML values");
                    foreach(var chunk in string.Join(" | ",row).Chunk(152))
                    {
                        var literal=new string(chunk).Replace("\\","\\\\").Replace("(","\\(").Replace(")","\\)");
                        Check(pdf.Contains("("+literal+") Tj"),"PDF values");
                    }
                }
            }
            Check(pdf.Contains("%%EOF"),"PDF trailer");
            Directory.Delete(folder,true);
        }
        Row drift=new() {["Direction"]="X",["OutputCase"]="WIND"};
        Check(StoryAudit.Matches("Story Drifts",drift,"WIND","X",null) &&
              !StoryAudit.Matches("Story Drifts",drift,"WIND","Y",null) &&
              !StoryAudit.Matches("Story Drifts",drift,"DEAD","X",null),"Story case and direction");
        var audit=JsonSerializer.Serialize(StoryAudit.Review(new(),[
            new("Centers Of Mass And Rigidity",1,new(){["Diaphragm"]="D1"}),
            new("Joint Assignments - Diaphragms",2,new(){["Diaphragm"]="D2"})],"X"));
        Check(audit.Contains("Missing rigidity") && audit.Contains("IDs differ") && audit.Contains("Story Forces"),"Incomplete story evidence");
        Check(StructuralTools.EndpointKey("I","J")==StructuralTools.EndpointKey("J","I") &&
            StructuralTools.EndpointKey("I","J")!=StructuralTools.EndpointKey("J","K"),"Shared endpoint pair detection");
        var svg=StructuralTools.Draw([new("<tag>&", [0,0,0],[0,0,3])],"XY","m");
        Check(!svg.Contains("<tag>") && !svg.Contains("NaN") && System.Xml.Linq.XElement.Parse(svg).Value.Contains("<tag>&"),"End-on escaped SVG");
        Row R(double p,double m)=>new() { ["P"]=p, ["M3"]=m, ["Obj"]="F1" };
        var signed=ResultControls.Envelope([R(-3,7),R(-3,8),R(2,9)],["P"],true,0);
        Check(signed[0].SourceRows.SequenceEqual([1,2]) && (double)signed[0].Rows[1]["M3"]! == 8 && signed[1].Value==2,"Concurrent force ties");
        BridgeControls.Record Control(string combo,double v)=>new(1,"results.json",1,"set",combo,"",v,new(){["ResistNeg"]=0});
        var tied=BridgeControls.Controls("DemandMin",[Control("a",-2),Control("a",-2),Control("b",-2),Control("c",-1.999)]);
        Check(tied.Length==2 && tied[0].Associated["ResistNeg"]==0,"Duplicate assignment and distinct ties");
        Check(BridgeControls.Controls("DemandMax",[Control("a",1),Control("b",Math.BitDecrement(1))]).Length==1,
            "Adjacent displayed values must not merge");
        Check(BridgeComparison.Classify([Control("a",1)],[Control("a",1) with { Associated=new(){["ResistNeg"]=2} }])
            =="provisional_control_difference","Associated resistance changed");
        Check(BridgeComparison.Classify([tied[0]],tied)=="provisional_additional_ties","Additional tie");
        Check(BridgeComparison.Classify([tied[0]],[tied[1]])=="provisional_control_difference","Changed combination");
        Check(BridgeComparison.Classify(tied,[])=="unverified","Missing partitioned control");
        Check(BridgeComparison.Classify(tied,[Control("a",2)])=="provisional_value_difference","Sign reversal");
        Check(BridgeComparison.Normalize("-1,25e3","Mu","N_m_C")==-1.25m &&
            BridgeComparison.Normalize("5.2","DCRatio","N_m_C")==5.2m,"Unit normalization");
        var source=JsonNode.Parse("""{"source_file":"copy1","files":[{"Sha256":"abc"}],"identity":{"Units":"kN_m_C"}}""")!;
        var copy=source.DeepClone();
        copy["source_file"]="copy2";
        Check(BridgeComparison.SameSource(source,copy),"Relocated reference");
        copy["identity"]!["Units"]="N_m_C";
        Check(!BridgeComparison.SameSource(source,copy),"Reject mixed units");
        copy=source.DeepClone();
        copy["files"]![0]!["Sha256"]="other";
        Check(!BridgeComparison.SameSource(source,copy),"Reject changed reference");
        var corrupted=copy.DeepClone();
        corrupted["files"]![0]!["Sha256"]="abc";
        corrupted["types"]=new JsonObject { ["r"]="Unexpected" };
        Check(!BridgeComparison.SameSource(source,corrupted),"Reject changed request type");
        var a=JsonNode.Parse("""
        {"keys":["object","case"],"object_map":{"old":"new"},"case_map":{"dead":"D"},
         "before":{"revision":"1","units":"kN_m_C","axes":"global","rows":[{"object":"old","case":"dead","F":2},{"object":"old","case":"L","F":1}]},
         "after":{"revision":"2","units":"kN_m_C","axes":"global","rows":[{"object":"new","case":"D","F":5}]}}
        """)!.AsObject();
        var changes=JsonSerializer.SerializeToNode(RevisionTools.Compare(a,true))!["changes"]!.AsArray();
        Check(changes.Count==2 && (double)changes[0]!["delta"]! == 3 && (string?)changes[1]!["kind"]=="removed","Revision mapping");
        var input=JsonNode.Parse("""
        {"case":"D","units":"kN_m_C","case_type":"linear_static","origin":[0,0,0],"force_tolerance":0,"moment_tolerance":0,
         "inventory":{"distributed":[],"other":[],"concentrated":[],
          "self_weight":[{"id":"a","case":"D","units":"kN_m_C","axes":"global","at":[2,0,0],"force":[0,0,-5],"moment":[0,0,0]}],
          "reactions":[{"id":"b","case":"D","units":"kN_m_C","axes":"global","at":[0,0,0],"force":[0,0,5],"moment":[0,-10,0]}]}}
        """)!.AsObject();
        bool Balanced()=> (bool)JsonSerializer.SerializeToNode(RevisionTools.Balance(input))!["supplied_resultants_balance"]!;
        Check(Balanced(),"Balanced inventory");
        input["inventory"]!["reactions"]![0]!["moment"]![1] = -9d;
        Check(!Balanced(),"Moment imbalance");
        input["inventory"]!["self_weight"]=new JsonArray();
        input["inventory"]!["distributed"]=JsonNode.Parse("""
        [{"id":"line","case":"D","units":"kN_m_C","axes":"local","basis":[[0,0,-1],[0,1,0],[1,0,0]],
          "at":[0,0,0],"end":[3,0,0],"q_start":[0,0,0],"q_end":[6,0,0]}]
        """);
        input["inventory"]!["reactions"]![0]!["force"]![2]=9d;
        input["inventory"]!["reactions"]![0]!["moment"]![1]=-18d;
        Check(Balanced(),"Triangular load in local axes");
        JsonNode Review()=>JsonSerializer.SerializeToNode(RevisionTools.Balance(input))!;
        Check((string?)Review()["assessment"]=="residuals_only","Unchecked coverage");
        input["expected_ids"]=JsonNode.Parse("""
        {"concentrated":[],"distributed":["line"],"self_weight":[],"other":[],"reactions":["b"]}
        """);
        input["origin"]=JsonNode.Parse("[1,0,0]");
        var review=Review();
        Check((string?)review["assessment"]=="balanced" &&
              (double)review["contributions"]![0]!["moment"]![1]! == 9 &&
              (double)review["contributions"]![1]!["moment"]![1]! == -9,"Shifted line and support moments");
        input["expected_ids"]!["self_weight"]=JsonNode.Parse("""["weight","counterweight"]""");
        review=Review();
        Check((string?)review["assessment"]=="incomplete" && !Balanced() &&
              review["missing"]!.AsArray().Count==2,"Zero residual hides missing contributions");
        input["expected_ids"]!["distributed"]=new JsonArray();
        input["expected_ids"]!["self_weight"]=JsonNode.Parse("""["line"]""");
        review=Review();
        Check((string?)review["unexpected"]![0]!["group"]=="distributed" &&
              (string?)review["missing"]![0]!["group"]=="self_weight","Misclassified load");
        input["expected_ids"]!["distributed"]=JsonNode.Parse("""["line"]""");
        try { Review(); throw new Exception("Accepted duplicate expected IDs"); } catch (ArgumentException) { }
        input["expected_ids"]!["self_weight"]=new JsonArray();
        input["inventory"]!["reactions"]![0]!["force"]![2]=8d;
        Check((string?)Review()["assessment"]=="unbalanced","Force imbalance with matching IDs");
        input["inventory"]!["reactions"]![0]!["force"]![2]=9d;
        input["inventory"]!["distributed"]![0]!["basis"]![2]![0]=-1d;
        try { Balanced(); throw new Exception("Accepted reflected axes"); } catch (ArgumentException) { }
        Console.WriteLine("Reference, signed control, equilibrium and revision checks passed.");
    }
}
