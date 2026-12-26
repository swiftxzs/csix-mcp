using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;
using Row = System.Collections.Generic.Dictionary<string,object?>;

namespace CSiBridge.Mcp;

internal static class SapDiagnostics
{
    internal static void Register(McpServer server,CsiBridgeCom c)
    {
        void Tool(string name,string description,Dictionary<string,JsonObject> props,string[] required,Func<JsonObject,object> run)
        {
            server.AddTool(new McpToolDef {
                Name=name, Toolset="inspection", ReadOnly=true, Idempotent=true, Description=description,
                InputSchema=SchemaBuilder.Object(props,required), Handler=a=>c.Sta.RunAsync<object?>(()=>
                {
                    try { return run(a); }
                    catch(InvalidDataException e) { throw new CsiError(e.Message,CsiErrorCode.VERIFICATION_FAILED); }
                })
            });
        }
        Tool("get_buckling_factors","Signed buckling factors by native mode for a finished SAP2000 case.",
            new(){["case"]=Str("Buckling case")},["case"],a=>Results(c,a,"buckling"));
        Tool("get_time_history_envelope","Signed joint displacement extrema with concurrent components and native output times for one finished history.",
            new(){["case"]=Str("History case"),["joint"]=Str("Joint object"),["component"]=Str("Joint local component",["U1","U2","U3","R1","R2","R3"],"U1")},
            ["case","joint"],a=>Results(c,a,"history"));
        Tool("get_pushover_steps","Pair nonlinear static saved steps at a monitored joint with signed global base reactions. No capacity verdict.",
            new(){["case"]=Str("Nonlinear static case"),["joint"]=Str("Monitored joint object"),
                ["cursor"]=Int("Zero based offset",0),["limit"]=Int("Rows per page, 1..200",50)},
            ["case","joint"],a=>Results(c,a,"push"));
        Tool("inspect_sap_member","Inspect one frame or cable. Includes frame axial limits, hinge assignments and optional native design rows.",
            new(){["name"]=Str("Member ID"),["kind"]=Str("Member kind",["frame","cable"],"frame"),
                ["design"]=Str("Optional frame design summary",["none","steel","concrete_beam","concrete_column"],"none")},
            ["name"],a=>Member(c,a));
    }

    static string Required(JsonObject a,string key) => (string?)a[key] is {Length:>0} s && !string.IsNullOrWhiteSpace(s)
        ? s : throw new ArgumentException("Missing "+key);
    static double N(Row r,string key) => StructuralTools.Coordinate(r.GetValueOrDefault(key));
    static List<Row> Rows(CsiBridgeCom c,string method,params object[] args)
    {
        var output=c.Checked("Results."+method,args).Outputs;
        return CsiBridgeCom.RowsFromColumns(output,"NumberResults");
    }

    internal static void Validate(List<Row> rows,string name,string step,string? joint=null)
    {
        if(rows.Count==0) throw new InvalidDataException("No saved result rows for "+name);
        double previous=double.NegativeInfinity;
        foreach(var row in rows)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            double number=N(row,"StepNum");
            if ((string?)row.GetValueOrDefault("LoadCase")!=name ||
                !string.Equals((string?)row.GetValueOrDefault("StepType"),step,StringComparison.OrdinalIgnoreCase) ||
                number<=previous || joint!=null && (string?)row.GetValueOrDefault("Obj")!=joint)
                throw new InvalidDataException($"Expected unique ordered {step} rows for {name} and the requested object.");
            previous=number;
        }
    }

    internal static object[] Pair(List<Row> displacements,List<Row> reactions,string name,string joint)
    {
        Validate(displacements,name,"Step",joint);
        Validate(reactions,name,"Step");
        if (displacements.Count<2 || reactions.Count!=displacements.Count)
            throw new InvalidDataException("Save multiple matching nonlinear static steps.");
        return displacements.Select((r,i)=>{
            var b=reactions[i];
            double step=N(r,"StepNum");
            if (step!=N(b,"StepNum")) throw new InvalidDataException("Unmatched base reaction step.");
            return (object)new { source_row=i+1,step, U1=N(r,"U1"),U2=N(r,"U2"),U3=N(r,"U3"),
                FX=N(b,"FX"),FY=N(b,"FY"),FZ=N(b,"FZ") };
        }).ToArray();
    }

    static object Results(CsiBridgeCom c,JsonObject a,string kind)
    {
        string name=Required(a,"case");
        var statuses=Verification.Cases(c.Checked("Analyze.GetCaseStatus").Outputs);
        if (!statuses.TryGetValue(name,out int status)) throw new ArgumentException("Unknown case "+name);
        name=statuses.Keys.Single(k=>string.Equals(name,k,StringComparison.OrdinalIgnoreCase));
        var type=c.Checked("LoadCases.GetTypeOAPI",new object[]{name}).Outputs;
        int code=(int)type["CaseType"]!;
        if (kind switch {"buckling"=>code!=10, "history"=>code is not (5 or 6 or 7 or 8), _=>code!=2})
            throw new ArgumentException($"Incompatible native case type {code} for {kind}.");
        var report=new Row { ["case"]=name,["case_type"]=type,["native_status"]=status,
            ["solver_status"]=status switch {1=>"not_run",2=>"could_not_start",3=>"not_finished",_=>"finished"},
            ["units"]=c.GetPresentUnitsName(),["provenance"]=c.BuildProvenance(),["available"]=false };
        if(status!=4 || !c.IsModelLocked() || c.AnalyzedRevision is long rev && rev!=c.ModelRevision)
        {
            report["reason"]="Require a finished case and current locked analysis. Inspect solver diagnostics.";
            return report;
        }
        using var selected=OutputSelection.Use(c,[name],[]);
        report["available"]=true;
        if(kind=="buckling")
        {
            var modes=Rows(c,"BucklingFactor");
            Validate(modes,name,"Mode");
            foreach(var mode in modes) _=N(mode,"Factor");
            report["modes"]=modes;
            report["factor_units"]="dimensionless";
            return report;
        }
        string joint=Required(a,"joint");
        string option=kind=="push"?"NLStatic":code is 7 or 8?"DirectHist":"ModalHist";
        string set="Results.Setup.SetOption"+option;
        int Get() => (int)c.Checked("Results.Setup.GetOption"+option).Outputs["Value"]!;
        int saved=Get();
        Exception? restoreFailure=null;
        bool completed=false;
        try
        {
            if(saved!=2) c.Checked(set,new object[]{2});
            var rows=Rows(c,"JointDispl",joint,0);
            report["joint"]=joint;
            report["row_count"]=rows.Count;
            if(kind=="history")
            {
                string field=(string?)a["component"]??"U1";
                if(field is not ("U1" or "U2" or "U3" or "R1" or "R2" or "R3")) throw new ArgumentException("Unknown component");
                Validate(rows,name,"Time",joint);
                if(rows.Count<2) throw new InvalidDataException("Insufficient time steps");
                report["axis"]="joint local";
                report["time_field"]="StepNum (seconds)";
                report["controls"]=ResultControls.Envelope(rows,[field],true,0);
            }
            else
            {
                int offset=(int?)a["cursor"]??0, limit=(int?)a["limit"]??50;
                if(offset<0 || offset>rows.Count || limit is <1 or >200) throw new ArgumentException("Invalid page");
                var pairs=Pair(rows,Rows(c,"BaseReact"),name,joint);
                report["axes"]="Joint local translations and global signed base reactions";
                report["steps"]=pairs.Skip(offset).Take(limit).ToArray();
                if(limit<pairs.Length-offset) report["next_cursor"]=offset+limit;
            }
            completed=true;
        }
        finally
        {
            if(saved!=2)
            {
                try
                {
                    StaExecutor.Cleanup(()=>{
                        c.Checked(set,new object[]{saved});
                        if(Get()!=saved) restoreFailure=new InvalidDataException("Failed to restore "+option+" output option");
                    });
                }
                catch(Exception ex) { restoreFailure=ex; }
            }
        }
        if(completed && restoreFailure!=null) throw restoreFailure;
        return report;
    }

    static object Member(CsiBridgeCom c,JsonObject a)
    {
        string name=Required(a,"name"),kind=(string?)a["kind"]??"frame", design=(string?)a["design"]??"none";
        var report=new Row { ["name"]=name,["kind"]=kind,["units"]=c.GetPresentUnitsName(),["provenance"]=c.BuildProvenance() };
        Row Get(string method) => c.Checked(method,new object[]{name}).Outputs;
        if(kind=="cable" && design=="none")
        {
            report["section"]=Get("CableObj.GetProperty");
            report["geometry"]=Get("CableObj.GetCableData");
            report["points"]=Get("CableObj.GetPoints");
            return report;
        }
        if(kind!="frame") throw new ArgumentException("Design summaries require a frame");
        report["section"]=Get("FrameObj.GetSection");
        var limits=Get("FrameObj.GetTCLimits");
        report["limits"]=limits;
        report["axial_behavior"]=Behavior(limits);
        try
        {
            var hinges=Get("FrameObj.GetHingeAssigns_2");
            // SAP can return one placeholder element for an empty assignment list.
            if (hinges["NumberHinges"] is 0)
                foreach(var key in hinges.Keys.ToArray())
                    if(hinges[key] is List<object?>) hinges[key]=Array.Empty<object>();
            report["hinge_assignments"]=hinges;
        }
        catch(CsiError e) { report["hinge_unavailable"]=e.Message; }
        if(design=="none") return report;
        var method=design switch { "steel"=>"DesignSteel.GetSummaryResults","concrete_beam"=>"DesignConcrete.GetSummaryResultsBeam",
            "concrete_column"=>"DesignConcrete.GetSummaryResultsColumn", _=>throw new ArgumentException("Unknown design type") };
        report["design"]=design;
        report["design_available"]=false;
        if(!c.IsModelLocked() || c.AnalyzedRevision is long rev && rev!=c.ModelRevision ||
            c.Invoke(method.Split('.')[0]+".GetResultsAvailable").Ret is not true)
        {
            report["reason"]="No current native design results available.";
            return report;
        }
        var output=c.Checked(method,new Row{["Name"]=name,["ItemType"]=0}).Outputs;
        var rows=CsiBridgeCom.RowsFromColumns(output,"NumberItems");
        if(rows.Any(r=>(string?)r.GetValueOrDefault("FrameName")!=name)) throw new InvalidDataException("Wrong member in summary");
        bool available=rows.Any(HasCombination);
        report["design_available"]=available;
        if(!available) report["reason"]="No governing combination in the native summary. Review design inputs and native messages.";
        report["design_rows"]=rows;
        return report;
    }

    internal static bool HasCombination(Row row) => row.Any(pair =>
        (pair.Key=="ComboName" || pair.Key.EndsWith("Combo",StringComparison.Ordinal)) &&
        pair.Value is string combo && !string.IsNullOrWhiteSpace(combo));

    internal static string Behavior(Row limits)
    {
        bool zeroC=limits["LimitCompressionExists"] is true && N(limits,"LimitCompression")==0;
        bool zeroT=limits["LimitTensionExists"] is true && N(limits,"LimitTension")==0;
        return (zeroC,zeroT) switch { (true,true)=>"both_limits_zero",(true,false)=>"tension_only",
            (false,true)=>"compression_only",_=>"no_zero_limit" };
    }
}
