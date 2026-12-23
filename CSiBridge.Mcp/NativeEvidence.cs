using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class NativeEvidence
{
    internal static void Register(McpServer server,CsiBridgeCom c)
    {
        void Tables(string name,params string[] terms)
        {
            server.AddTool(new McpToolDef {
                Name=name, ReadOnly=true, Idempotent=true, Toolset="inspection",
                Description="Inspect native "+string.Join(", ",terms)+" tables under current CSI display filters. Returns raw evidence with source row numbers. No code checks.",
                InputSchema=SchemaBuilder.Object(new() {
                    ["table"]=Str("Exact native table key from the returned inventory"),
                    ["cursor"]=Int("First row offset per table",0), ["limit"]=Int("Rows per table, 1..500",50)
                }),
                Handler=a=>c.Sta.RunAsync<object?>(()=>Read(c,terms,a))
            });
        }
        if (c.ProductCfg.IsBridge || c.UnifiedMode)
        {
            foreach(var tool in new[]{"get_bridge_design_status","get_bridge_design_diagnostics"})
                server.AddTool(new McpToolDef {
                    Name=tool, Toolset="bridge", ReadOnly=true, Idempotent=true,
                    Description="Native request status by bridge and station status table across all bridges. Diagnostics include demand validation.",
                    InputSchema=SchemaBuilder.Object(new(){ ["name"]=Str("Exact bridge object name") },["name"]),
                    Handler=a=>c.Sta.RunAsync<object?>(()=>
                    {
                        string bridge=(string)a["name"]!;
                        var requests=c.Checked("BridgeDesign.GetRequestsSuper",new object[]{bridge}).Outputs;
                        var demands=tool.EndsWith("diagnostics")?BridgeDemands.Inspect(c,bridge,true):null;
                        const string key="Bridge Super Design - Design Result Status";
                        var stations=Read(c,[key],new(),out var rows);
                        var names=(requests.GetValueOrDefault("RequestName") as List<object?> ?? []).Select(x=>x?.ToString()??"").ToArray();
                        var statuses=requests.GetValueOrDefault("RequestStatus") as List<object?> ?? [];
                        var summary=RequestSummary(bridge,names,statuses,rows,demands);
                        return new { bridge,requests,demands,stations,request_summary=summary,
                            scope="Summary uses visible rows for the named bridge. Raw station preview includes all bridges. Available results do not establish design adequacy." };
                    })
                });
            Tables("get_bridge_design_results","Bridge Super Design ");
            Tables("get_bridge_rating_results","Bridge Rating","Bridge Super Rating","Load Rating");
            Tables("inspect_construction_stages","Staged Construction","Stage Definitions","Nonlinear Stage Data");
            server.AddTool(new McpToolDef {
                Name="validate_staged_construction", Toolset="bridge", ReadOnly=true, Idempotent=true,
                Description="Check visible model-wide stage sequence, group operations, load references and one bridge's demand dependencies. No design or code verdict.",
                InputSchema=SchemaBuilder.Object(new(){ ["name"]=Str("Exact bridge object name") },["name"]),
                Handler=a=>c.Sta.RunAsync<object?>(()=>StageAudit.Read(c,(string)a["name"]!))
            });
            foreach (bool moving in new[] {true,false})
                server.AddTool(new McpToolDef {
                    Name=moving?"audit_moving_loads":"audit_prestress", Toolset="bridge", ReadOnly=true, Idempotent=true,
                    Description=moving
                        ? "Check visible model-wide moving cases, lane assignments, floating lanes, vehicles and classes. No code verdict."
                        : "Check model tendon geometry, sections, prestress loads and loss inputs. Missing evidence is reported separately.",
                    InputSchema=SchemaBuilder.Object(new()),
                    Handler=_=>c.Sta.RunAsync<object?>(()=>BridgeLoadAudit.Read(c,moving))
                });
            Tables("inspect_moving_loads","Moving Load","Vehicle","Lane Definition","Lane Centerline");
            Tables("inspect_prestress","Tendon","Prestress");
        }
        if (c.ProductCfg.IsEtabs || c.UnifiedMode)
        {
            StoryAudit.Register(server,c);
            Tables("get_story_drifts","Story Drifts","Story Max Over Avg Drifts");
            Tables("get_story_forces","Story Forces");
            Tables("get_story_stiffness","Story Stiffness");
            Tables("get_diaphragm_assignments","Diaphragm Assignments","Assignments - Diaphragm");
            Tables("get_mass_rigidity_centers","Centers Of Mass And Rigidity");
            Tables("get_pier_spandrel_results","Pier Design","Spandrel Design");
            Tables("get_modal_mass_participation","Modal Participating Mass Ratios");
        }
        if (c.ProductCfg.IsSap2000 || c.UnifiedMode)
        {
            StructuralTools.RegisterGeneration(server,c);
            SapDiagnostics.Register(server,c);
            Tables("get_hinge_states","Hinge Results","Hinge States","Hinge State","Hinge Deformation");
            Tables("get_buckling_modes","Buckling Factors","Buckling Modes");
            Tables("get_pushover_curve","Pushover Curve","Static Pushover");
            Tables("get_cable_assignments","Cable Assignments","Cable Section","Tension/Compression Limits","Tension-Compression Limits","Connectivity - Cable");
            Tables("get_frame_design_results","Steel Frame Design","Concrete Frame Design","Steel Design Summary","Concrete Design Summary","Steel Design 1 - Summary","Concrete Design 1 - Summary","Concrete Design 2 - Summary");
        }
    }

    internal static object RequestSummary(string bridge,string[] names,List<object?> statuses,
        List<Dictionary<string,object?>> rows,Dictionary<string,object?>? demands)
    {
        var assignments=demands?.GetValueOrDefault("demand_sets") as Dictionary<string,object?>[] ?? [];
        var issues=demands?.GetValueOrDefault("issues") as HashSet<string> ?? [];
        var byRequest=rows.Select((r,i)=>(r,index:i+1)).Where(x=>x.r.GetValueOrDefault("BridgeObj")?.ToString()==bridge)
            .ToLookup(x=>x.r.GetValueOrDefault("DesReqName")?.ToString());
        return names.Select((name,i)=>{
            var stations=byRequest[name].ToArray();
            var problems=stations.Where(x=>x.r.GetValueOrDefault("Status")?.ToString()!="0").ToArray();
            var status=statuses.Count==names.Length?statuses[i]?.ToString():null;
            return new { request=name,native_status=status,visible_station_rows=stations.Length,
                result_state=status==null?"unknown":status!="4"?"request_incomplete":stations.Length==0?"no_visible_rows":
                    problems.Length>0?"station_issues":"results_available",
                station_issue_count=problems.Length,
                station_issues=problems.Take(10).Select(x=>new {source_row=x.index,station=x.r.GetValueOrDefault("Station"),
                    side=x.r.GetValueOrDefault("Location"),status=x.r.GetValueOrDefault("Status"),message=x.r.GetValueOrDefault("Message")}),
                demand_count=demands==null?(int?)null:assignments.Count(r=>r.GetValueOrDefault("DesReqName")?.ToString()==name),
                demand_issues=issues.Where(s=>s.StartsWith(name+":",StringComparison.Ordinal)||s.StartsWith(name+"/",StringComparison.Ordinal))
            };
        }).ToArray();
    }

    static object Read(CsiBridgeCom c,string[] terms,JsonObject args) => Read(c,terms,args,out _);

    static object Read(CsiBridgeCom c,string[] terms,JsonObject args,out List<Dictionary<string,object?>> source)
    {
        source=[];
        int limit=(int?)args["limit"]??50,offset=(int?)args["cursor"]??0;
        if (offset<0 || limit is <1 or >500) throw new ArgumentException("Invalid page");
        var inventory=c.Checked("DatabaseTables.GetAvailableTables").Outputs;
        var available=CsiBridgeCom.RowsFromColumns(inventory,CsiBridgeCom.CountKey(inventory))
            .Select(r=>(string)r["TableKey"]!).Where(k=>terms.Any(t=>k.Contains(t,StringComparison.OrdinalIgnoreCase)))
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        string? table=(string?)args["table"];
        if (table!=null && !available.Contains(table)) throw new ArgumentException("Unavailable or unrelated table");
        List<object> tables=[];
        List<string> unavailable=[];
        foreach(string key in table==null ? available.Take(6) : new[]{table})
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            try
            {
                var data=BridgeDemands.Table(c,key);
                if (key=="Bridge Super Design - Design Result Status") source=data;
                var rows=data.Skip(offset).Take(limit).Select((values,i)=>new { source_row=offset+i+1,values }).ToArray();
                tables.Add(new {key,total=data.Count,rows,next_cursor=offset+rows.Length<data.Count?(int?)(offset+rows.Length):null});
            }
            catch(CsiError ex) { unavailable.Add(key+" - "+ex.Message); }
        }
        return new { available,tables,unavailable,unsupported=available.Length==0,
            omitted_tables=available.Length-tables.Count-unavailable.Count,
            scope="Current native display selection. Empty rows do not establish completeness. No combined envelope or code verdict.",
            units=c.GetPresentUnitsName(),provenance=c.BuildProvenance() };
    }
}
