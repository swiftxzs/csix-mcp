using System.Globalization;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;
using Row = System.Collections.Generic.Dictionary<string,object?>;

namespace CSiBridge.Mcp;

internal static class StoryAudit
{
    internal static void Register(McpServer server,CsiBridgeCom c) => server.AddTool(new McpToolDef
    {
        Name="audit_story_results",Toolset="inspection",ReadOnly=true,Idempotent=true,
        Description="Check ETABS floor coverage for one finished case and direction under current display filters. Raw evidence by default; pass standard (ASCE7-22 or EC8) and/or allowable_drift for opt-in screening with clause citations.",
        InputSchema=SchemaBuilder.Object(new() {
            ["case"]=Str("Exact analysis case"),["direction"]=Str("Global direction",["X","Y"]),
            ["story"]=Str("Optional story name to restrict the returned detail"),
            ["modal_case"]=Str("Optional modal case for participating mass rows"),
            ["standard"]=Str("Optional screening standard for irregularity checks",["ASCE7-22","EC8"]),
            ["allowable_drift"]=Num("Optional allowable interstory drift ratio limit (e.g. 0.020)")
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
        string? floor=(string?)a["story"],modal=(string?)a["modal_case"],standard=(string?)a["standard"];
        double? allowableDrift=(double?)a["allowable_drift"];
        if(axis is not ("X" or "Y")) throw new ArgumentException("Expected X or Y");
        if(standard!=null && standard is not ("ASCE7-22" or "EC8")) throw new ArgumentException("Supported standards: ASCE7-22, EC8");
        if(allowableDrift.HasValue && (!double.IsFinite(allowableDrift.Value) || allowableDrift.Value<=0))
            throw new ArgumentException("Specify positive allowable_drift");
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
        if(standard!=null || allowableDrift.HasValue)
            report["screening"]=Screen(standard,axis,stories,data,allowableDrift);
        return report;
    }

    static double? ParseDouble(object? value)
    {
        if(value is double d && double.IsFinite(d)) return d;
        if(value is int i) return i;
        if(value is long l) return l;
        var text=value?.ToString()?.Trim();
        if(string.IsNullOrEmpty(text)) return null;
        if(double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var parsed) && double.IsFinite(parsed))
            return parsed;
        if(text.Contains(',') && !text.Contains('.') &&
            double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var comma) && double.IsFinite(comma))
            return comma;
        return null;
    }

    internal static object Screen(string? standard,string axis,IReadOnlyList<Row> stories,IReadOnlyList<Evidence> rows,double? allowableDrift)
    {
        var findings=new List<object>();
        var checks=new List<string>();
        var incomplete=new List<string>();
        var ordered=stories.Select(s=>(Name:Field(s,"StoryNames"),Elev:ParseDouble(s.GetValueOrDefault("StoryElevs"))))
            .Where(s=>s.Name!="")
            .OrderBy(s=>s.Elev ?? double.MaxValue)
            .ToList();
        var byStory=rows.Where(r=>r.Table!=Modal).ToLookup(r=>Field(r.Values,"Story"));

        if(standard is "ASCE7-22" or "EC8")
        {
            checks.Add("torsional_irregularity");
            string clause=standard=="ASCE7-22" ? "ASCE 7-22 Table 12.3-1 (1a/1b)" : "EN 1998-1 §4.2.3.2 (advisory max/avg drift ratio)";
            foreach(var s in ordered)
            {
                var ratios=byStory[s.Name].Where(r=>r.Table==Ratio)
                    .Select(r=>(Row:r.SourceRow,Val:ParseDouble(r.Values.GetValueOrDefault("Ratio"))))
                    .Where(x=>x.Val.HasValue).ToList();
                if(ratios.Count==0) { incomplete.Add($"{s.Name}: missing {Ratio}"); continue; }
                var peak=ratios.MaxBy(x=>x.Val!.Value);
                double v=peak.Val!.Value;
                if(standard=="ASCE7-22" && v>1.4)
                    findings.Add(new { story=s.Name,check="torsional_irregularity",severity="extreme",clause,ratio=v,threshold=1.4,source_row=peak.Row });
                else if(v>1.2)
                    findings.Add(new { story=s.Name,check="torsional_irregularity",severity=standard=="ASCE7-22"?"irregular":"advisory",clause,ratio=v,threshold=1.2,source_row=peak.Row });
            }

            checks.Add("soft_story_stiffness");
            string stiffCol="Stiff"+axis;
            string sClause=standard=="ASCE7-22" ? "ASCE 7-22 Table 12.3-2 (1a/1b)" : "EN 1998-1 §4.2.3.3 (advisory vertical stiffness)";
            var stiffByStory=new List<(string Name,double? K,int? Row)>();
            foreach(var s in ordered)
            {
                var vals=byStory[s.Name].Where(r=>r.Table==Stiffness)
                    .Select(r=>(Row:r.SourceRow,Val:ParseDouble(r.Values.GetValueOrDefault(stiffCol))))
                    .Where(x=>x.Val is > 0).ToList();
                if(vals.Count==0) { stiffByStory.Add((s.Name,null,null)); incomplete.Add($"{s.Name}: missing {stiffCol}"); }
                else
                {
                    var min=vals.MinBy(x=>x.Val!.Value);
                    stiffByStory.Add((s.Name,min.Val,min.Row));
                }
            }
            for(int i=0;i<stiffByStory.Count-1;i++)
            {
                var cur=stiffByStory[i]; var above=stiffByStory[i+1];
                if(!cur.K.HasValue || !above.K.HasValue) continue;
                double ratioAbove=cur.K.Value/above.K.Value;
                double? avg3=i+3<stiffByStory.Count && stiffByStory[i+1].K.HasValue && stiffByStory[i+2].K.HasValue && stiffByStory[i+3].K.HasValue
                    ? (stiffByStory[i+1].K!.Value+stiffByStory[i+2].K!.Value+stiffByStory[i+3].K!.Value)/3.0 : null;
                double? ratioAvg3=avg3 is > 0 ? cur.K.Value/avg3.Value : null;
                if(standard=="ASCE7-22")
                {
                    if(ratioAbove<0.60 || ratioAvg3 is < 0.70)
                        findings.Add(new { story=cur.Name,check="soft_story_stiffness",severity="extreme",clause=sClause,
                            stiffness=cur.K.Value,ratio_to_above=Math.Round(ratioAbove,4),ratio_to_3_above_avg=ratioAvg3 is double r3?Math.Round(r3,4):(double?)null,source_row=cur.Row });
                    else if(ratioAbove<0.70 || ratioAvg3 is < 0.80)
                        findings.Add(new { story=cur.Name,check="soft_story_stiffness",severity="irregular",clause=sClause,
                            stiffness=cur.K.Value,ratio_to_above=Math.Round(ratioAbove,4),ratio_to_3_above_avg=ratioAvg3 is double r3?Math.Round(r3,4):(double?)null,source_row=cur.Row });
                }
                else if(ratioAbove<0.70)
                {
                    findings.Add(new { story=cur.Name,check="soft_story_stiffness",severity="advisory",clause=sClause,
                        stiffness=cur.K.Value,ratio_to_above=Math.Round(ratioAbove,4),source_row=cur.Row });
                }
            }
        }

        if(allowableDrift.HasValue)
        {
            checks.Add("allowable_drift");
            foreach(var s in ordered)
            {
                var drifts=byStory[s.Name].Where(r=>r.Table==Drift)
                    .Select(r=>(Row:r.SourceRow,Val:ParseDouble(r.Values.GetValueOrDefault("Drift"))))
                    .Where(x=>x.Val.HasValue).ToList();
                if(drifts.Count==0) { incomplete.Add($"{s.Name}: missing {Drift}"); continue; }
                var peak=drifts.MaxBy(x=>Math.Abs(x.Val!.Value));
                double absVal=Math.Abs(peak.Val!.Value);
                if(absVal>allowableDrift.Value)
                    findings.Add(new { story=s.Name,check="allowable_drift",severity="exceeds_limit",
                        drift=peak.Val.Value,allowable_drift=allowableDrift.Value,utilization=Math.Round(absVal/allowableDrift.Value,4),source_row=peak.Row });
            }
        }

        return new
        {
            standard=standard??"custom_drift",
            axis,
            allowable_drift=allowableDrift,
            checks_performed=checks,
            finding_count=findings.Count,
            findings,
            incomplete_stories=incomplete.Distinct().ToArray(),
            disclaimer="Screening only from visible CSI tables. Confirm diaphragm classification, Cd/Ax amplification, torsional radius and full code provisions before design decisions."
        };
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
