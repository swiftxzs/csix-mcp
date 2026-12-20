using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;
using Row = System.Collections.Generic.Dictionary<string,object?>;

namespace CSiBridge.Mcp;

internal static class StoryAudit
{
    internal static void Register(McpServer server,CsiBridgeCom c) => server.AddTool(new McpToolDef
    {
        Name="audit_story_results",Toolset="inspection",ReadOnly=true,Idempotent=true,
        Description="Check ETABS floor coverage for one finished case and direction under current display filters. Raw evidence only. No irregularity verdict.",
        InputSchema=SchemaBuilder.Object(new() {
            ["case"]=Str("Exact analysis case"),["direction"]=Str("Global direction",["X","Y"]),
            ["story"]=Str("Optional story name to restrict the returned detail"),
            ["modal_case"]=Str("Optional modal case for participating mass rows")
        },["case","direction"]),
        Handler=a=>c.Sta.RunAsync<object?>(()=>Read(c,a))
    });

    const string Forces="Story Forces", Drift="Story Drifts", Ratio="Story Max Over Avg Drifts",
        Stiffness="Story Stiffness", Centers="Centers Of Mass And Rigidity", Joints="Joint Assignments - Diaphragms",
        Shells="Area Assignments - Diaphragms", Modal="Modal Participating Mass Ratios";
    internal record Evidence(string Table,int SourceRow,Row Values);
    static string Field(Row r,string key)=>r.GetValueOrDefault(key)?.ToString()?.Trim()??"";

    static object Read(CsiBridgeCom c,JsonObject a)
    {
        string name=(string)a["case"]!,axis=(string)a["direction"]!;
        string? floor=(string?)a["story"],modal=(string?)a["modal_case"];
        if(axis is not ("X" or "Y")) throw new ArgumentException("Expected X or Y");
        var status=Verification.Cases(c.Checked("Analyze.GetCaseStatus").Outputs);
        int Status(string id)=>status.TryGetValue(id,out int value) ? value : throw new ArgumentException("Unknown case "+id);
        var report=new Row {["case"]=name,["native_status"]=Status(name),["direction"]=axis,
            ["units"]=c.GetPresentUnitsName(),["provenance"]=c.BuildProvenance(),["available"]=false,
            ["scope"]="Current display filters. First 20 rows per story and table. Raw display values. No code or irregularity verdict."};
        if(Status(name)!=4 || !c.IsModelLocked() || c.AnalyzedRevision is long rev && rev!=c.ModelRevision)
        {
            report["reason"]="Requires a finished case and current locked analysis";
            return report;
        }
        var stories=CsiBridgeCom.RowsFromColumns(c.Checked("Story.GetStories_2").Outputs,"NumberStories");
        if(stories.Count==0 || stories.Any(s=>Field(s,"StoryNames")=="") ||
            stories.Select(s=>Field(s,"StoryNames")).Distinct().Count()!=stories.Count)
            throw new CsiError("Missing or ambiguous story names",CsiErrorCode.VERIFICATION_FAILED);
        if(floor!=null && !stories.Any(s=>Field(s,"StoryNames")==floor)) throw new ArgumentException("Unknown story");
        var issues=new List<string>();
        var tables=new List<string>{Forces,Drift,Ratio,Stiffness,Centers,Joints};
        if(Engineering.Names(c,"AreaObj.GetNameList").Count>0) tables.Add(Shells);
        if(modal!=null)
        {
            report["modal_case"]=modal;
            report["modal_status"]=Status(modal);
            if(Status(modal)==4) tables.Add(Modal);
            else issues.Add("Modal case unfinished");
        }
        var data=new List<Evidence>();
        foreach(var table in tables)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            try
            {
                var rows=BridgeDemands.Table(c,table);
                for(int i=0;i<rows.Count;i++)
                    if(Matches(table,rows[i],name,axis,modal)) data.Add(new(table,i+1,rows[i]));
            }
            catch(CsiError e) { issues.Add(table+" - "+e.Message); }
        }
        var byFloor=data.Where(r=>r.Table!=Modal).ToLookup(r=>Field(r.Values,"Story"));
        var resultRows=data.Where(x=>x.Table is Forces or Drift or Ratio or Stiffness).ToList();
        var known=stories.Select(s=>Field(s,"StoryNames")).ToHashSet();
        report["unmatched_stories"]=resultRows.Select(r=>Field(r.Values,"Story")).Distinct().Except(known).ToArray();
        var selected=stories.Where(s=>floor==null || Field(s,"StoryNames")==floor).ToArray();
        report["available"]=resultRows.Any(r=>known.Contains(Field(r.Values,"Story")) && (floor==null || Field(r.Values,"Story")==floor));
        report["stories"]=selected.Select(s=>Review(s,byFloor[Field(s,"StoryNames")].ToList(),axis)).ToArray();
        if(modal!=null)
        {
            var modes=data.Where(r=>r.Table==Modal).ToArray();
            report["mode_count"]=modes.Length;
            report["modal_rows"]=modes.Take(100).ToArray();
            if(modes.Length==0) issues.Add("No visible modal participation rows");
        }
        report["issues"]=issues;
        return report;
    }

    internal static bool Matches(string table,Row row,string name,string axis,string? modal) => table switch
    {
        Modal=>modal!=null && Field(row,"Case")==modal,
        Joints or Shells or Centers=>true,
        _=>Field(row,"OutputCase")==name && (table is not (Drift or Ratio) || Field(row,"Direction")==axis)
    };

    internal static object Review(Row story,List<Evidence> rows,string axis)
    {
        var issues=new List<string>();
        foreach(string key in new[]{Forces,Drift,Ratio,Stiffness,Centers})
            if(!rows.Any(r=>r.Table==key)) issues.Add("Missing visible rows for "+key);
        bool Missing(Evidence r,string field)=>Field(r.Values,field)=="";
        foreach(var r in rows.Where(r=>r.Table==Forces))
            if(Missing(r,"V"+axis) || Missing(r,axis=="X"?"MY":"MX") || Missing(r,"Location"))
                issues.Add("Incomplete force row "+r.SourceRow);
        if(rows.Any(r=>r.Table==Drift && Missing(r,"Drift"))) issues.Add("Missing drift values");
        if(rows.Any(r=>r.Table==Ratio && Missing(r,"Ratio"))) issues.Add("Missing max-to-average drift ratio");
        var centers=rows.Where(r=>r.Table==Centers).ToArray();
        if(centers.Any(r=>Missing(r,"Diaphragm"))) issues.Add("Missing center diaphragm ID");
        if(centers.Any(r=>Missing(r,"XCR") || Missing(r,"YCR"))) issues.Add("Missing rigidity coordinates");
        if(centers.Any(r=>Missing(r,"XCM") || Missing(r,"YCM"))) issues.Add("Missing mass coordinates");
        string[] Ids(IEnumerable<Evidence> records)=>records.Select(r=>Field(r.Values,"Diaphragm"))
            .Where(id=>id is not ("" or "None" or "From Shell Object")).Distinct().Order().ToArray();
        var assigned=Ids(rows.Where(r=>r.Table is Joints or Shells));
        var referenced=Ids(centers);
        if(assigned.Length==0) issues.Add("No explicit diaphragm assignment visible");
        if(assigned.Except(referenced).Any() || referenced.Except(assigned).Any()) issues.Add("Diaphragm IDs differ across visible tables");
        return new {story,assigned,center_diaphragms=referenced,issues,
            tables=rows.GroupBy(r=>r.Table).Select(g=>new {key=g.Key,count=g.Count(),rows=g.Take(20).ToArray()}).ToArray()};
    }
}
