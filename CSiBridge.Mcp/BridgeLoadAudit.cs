using System.Globalization;
using Row = System.Collections.Generic.Dictionary<string,object?>;

namespace CSiBridge.Mcp;

internal sealed class BridgeLoadAudit
{
    internal readonly HashSet<string> Issues = [];
    internal readonly HashSet<string> Missing = [];
    readonly Dictionary<string,int> tables = [];
    static string F(Row row,string key) => row.GetValueOrDefault(key)?.ToString()?.Trim() ?? "";
    static bool Number(Row r,string key,out double n) =>
        double.TryParse(F(r,key).Replace(',','.'), NumberStyles.Float,CultureInfo.InvariantCulture,out n) && double.IsFinite(n);
    static int Count(Row r,string key) => int.TryParse(F(r,key),out int n) && n>=0 ? n : -1;
    static bool Blank(Row r) => r.Values.All(v=>string.IsNullOrWhiteSpace(v?.ToString()));
    static HashSet<string> Names(IEnumerable<Row> rows,string field) =>
        rows.Select(r=>F(r,field)).Where(x=>x.Length>0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static Row Read(CsiBridgeCom c,bool moving)
    {
        var audit=new BridgeLoadAudit();
        Row result=moving ? audit.Moving(key=>{
            StaExecutor.Token.ThrowIfCancellationRequested();
            try
            {
                var rows=BridgeDemands.Table(c,key);
                if(rows is [var one] && Blank(one)) rows.Clear();
                audit.tables[key]=rows.Count;
                return rows;
            }
            catch(CsiError e) { audit.Missing.Add($"{key}: {e.Message}"); return []; }
        }) : audit.Prestress(c);
        result["issues"]=audit.Issues;
        result["unavailable"]=audit.Missing;
        result["checks_passed"]=audit.Issues.Count==0 && audit.Missing.Count==0;
        result["status"]=audit.Issues.Count>0 ? "issues" : audit.Missing.Count>0 ? "incomplete" : "checked";
        result["table_rows"]=audit.tables;
        result["units"]=c.GetPresentUnitsName();
        result["provenance"]=c.BuildProvenance();
        return result;
    }

    internal const string Cases="Load Case Definitions", Assign="Case - Moving Load 1 - Lane Assignments",
        Loaded="Case - Moving Load 2 - Lanes Loaded", Factors="Case - Moving Load 3 - MultiLane Factors",
        Lanes="Lane Definition Data", Floating="Floating Lane Definition Data",
        Vehicles="Vehicles 2 - General Vehicles 1 - General", Classes="Vehicles 4 - Vehicle Classes",
        VehicleLoads="Vehicles 3 - General Vehicles 2 - Loads";

    internal Row Moving(Func<string,List<Row>> read)
    {
        var cases=read(Cases).Where(r=>F(r,"Type")=="LinMoving").ToList();
        var ids=Names(cases,"Case");
        if(ids.Count==0) Missing.Add("No visible LinMoving cases.");
        if(ids.Count!=cases.Count) Issues.Add("Duplicate or unnamed moving case.");
        var lanes=read(Lanes);
        var laneIds=Names(lanes,"Lane");
        var floating=Names(lanes.Where(r=>F(r,"LaneType")=="Floating Lane Set"),"Lane");
        var valid=new HashSet<string>(laneIds,StringComparer.OrdinalIgnoreCase);
        valid.ExceptWith(floating);
        if(floating.Count>0)
            foreach(var row in read(Floating))
            {
                string lane=F(row,"Lane"), child=F(row,"FLaneName");
                if(!floating.Contains(lane) || child=="" || !valid.Add($"<{lane}>{child}"))
                    Issues.Add($"Invalid or duplicate floating lane {lane}/{child}.");
                if(!Number(row,"Width",out double width) || width<=0) Issues.Add($"Invalid floating lane width {lane}/{child}.");
            }
        var vehicles=Names(read(Vehicles),"VehName");
        var loadedVehicles=Names(read(VehicleLoads),"VehName");
        var classes=read(Classes);
        var classIds=Names(classes,"VehClass");
        foreach(var row in classes)
        {
            string id=F(row,"VehClass"), v=F(row,"VehName");
            if(id=="" || !vehicles.Contains(v)) Issues.Add($"Invalid class or vehicle reference {id}/{v}.");
            if(!loadedVehicles.Contains(v)) Missing.Add($"No visible general vehicle loads for {v}.");
            Scale(row,$"Class {id}/{v}");
        }
        var classMembers=classes.ToLookup(r=>F(r,"VehClass"),StringComparer.OrdinalIgnoreCase);
        var trace=new List<object>();
        var assignments=read(Assign);
        var loaded=read(Loaded);
        static (string,int) Key(Row r) => (F(r,"Case"),Count(r,"AssignNum"));
        var members=loaded.ToLookup(Key);
        var seen=new HashSet<(string,int)>();
        foreach(var r in assignments)
        {
            var key=Key(r);
            string at=$"{key.Item1} assignment {key.Item2}";
            if(!seen.Add(key) || key.Item2<1 || !ids.Contains(key.Item1)) Issues.Add($"Invalid or duplicate {at}.");
            if(!classIds.Contains(F(r,"VehClass"))) Issues.Add($"{at}: missing vehicle class {F(r,"VehClass")}.");
            Scale(r,at);
            var names=Names(members[key],"Lane");
            if(trace.Count<50) trace.Add(new {
                source_row=trace.Count+1, assignment=r, lanes=names,
                vehicles=Names(classMembers[F(r,"VehClass")],"VehName")
            });
            int min=Count(r,"MinLoaded"),max=Count(r,"MaxLoaded");
            if(names.Count==0 || names.Count!=members[key].Count() || names.Count!=Count(r,"NumLanes"))
                Issues.Add($"{at}: missing, duplicate or inconsistent lane count.");
            if(min<0 || max<0 || min>names.Count || max>names.Count || max!=0 && min>max)
                Issues.Add($"{at}: inconsistent loaded lane limits.");
            foreach(string lane in names)
                if(!valid.Contains(lane)) Issues.Add($"{at}: unknown lane {lane}.");
        }
        foreach(var group in members)
            if(!seen.Contains(group.Key)) Issues.Add($"Orphan lane assignment {group.Key}.");
        var factors=read(Factors);
        var factorKeys=new HashSet<(string,int)>();
        foreach(var r in factors)
        {
            string id=F(r,"Case");
            int n=Count(r,"NumberLanes");
            if(!ids.Contains(id) || n<1 || !factorKeys.Add((id,n))) Issues.Add($"{id}: invalid or duplicate lane factor {n}.");
            Scale(r,$"{id} factor for {n} lanes");
        }
        foreach(var id in ids)
        {
            if(!seen.Any(k=>k.Item1==id)) Issues.Add($"{id}: no assignments.");
            if(!factorKeys.Any(k=>k.Item1==id)) Missing.Add($"{id}: no visible multilane factors.");
        }
        return new Row { ["moving_cases"]=ids, ["assignments"]=assignments.Count, ["assigned_lanes"]=Names(loaded,"Lane"),
            ["assignment_sample"]=trace, ["vehicle_classes"]=classIds.Count, ["vehicles"]=vehicles.Count,
            ["scope"]="Visible model-wide LinMoving and general vehicle tables. Zero maximum is allowed. No load effects or code checks." };

        void Scale(Row row,string label)
        {
            if(!Number(row,"ScaleFactor",out double value) || value==0) Issues.Add($"{label}: invalid or zero scale factor.");
        }
    }

    static readonly string[] LossFields=["CurvatureCoeff","WobbleCoeff","LossAnchorage","LossShortening","LossCreep","LossShrinkage","LossSteelRelax"];

    Row Prestress(CsiBridgeCom c)
    {
        var tendons=Engineering.Names(c,"TendonObj.GetNameList");
        if(tendons.Count==0) Missing.Add("No tendon objects. Prestress inputs could not be checked.");
        var patterns=Engineering.Names(c,"LoadPatterns.GetNameList").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sections=Engineering.Names(c,"PropTendon.GetNameList").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var detail=new List<object>();
        int total=0;
        foreach(string id in tendons)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            Row Get(string method) => c.Checked("TendonObj."+method,new object[]{id}).Outputs;
            try
            {
                string section=F(Get("GetProperty"),"PropName");
                if(!sections.Contains(section)) Issues.Add($"{id}: missing tendon section {section}.");
                var geometry=Get("GetTendonGeometry");
                var loads=Get("GetLoadForceStress");
                var points=CsiBridgeCom.RowsFromColumns(geometry,"NumberPoints");
                var rows=CsiBridgeCom.RowsFromColumns(loads,"NumberItems");
                if(points.Count!=Count(geometry,"NumberPoints") || rows.Count!=Count(loads,"NumberItems"))
                    Missing.Add($"{id}: inconsistent API array lengths.");
                CheckTendon(id,points,rows,patterns);
                total+=rows.Count;
                if(detail.Count<30) detail.Add(new { tendon=id,section,points=points.Count,loads=rows.Take(5),load_count=rows.Count });
            }
            catch(CsiError e) { Missing.Add($"{id}: {e.Message}"); }
        }
        return new Row { ["tendons"]=tendons.Count, ["load_assignments"]=total, ["sample"]=detail,
            ["scope"]="Model-wide TendonObj geometry, sections and force/stress inputs. Sample limited to 30 tendons and five loads each. No effective prestress calculation or code verdict." };
    }

    internal void CheckTendon(string id,List<Row> points,List<Row> loads,HashSet<string> patterns)
    {
        if(points.Count<2) Issues.Add($"{id}: insufficient geometry.");
        (double,double,double)? last=null;
        for(int i=0;i<points.Count;i++)
        {
            var r=points[i];
            if(!Number(r,"X",out double x) || !Number(r,"Y",out double y) || !Number(r,"Z",out double z))
                Issues.Add($"{id}: invalid coordinate at point {i+1}.");
            else
            {
                if(last==(x,y,z)) Issues.Add($"{id}: coincident points {i} and {i+1}.");
                last=(x,y,z);
            }
        }
        if(loads.Count==0) Missing.Add($"{id}: no force/stress assignment or loss data.");
        int index=0;
        foreach(var r in loads)
        {
            string at=$"{id} load {++index}";
            if(F(r,"TendonName")!=id || !patterns.Contains(F(r,"LoadPat"))) Issues.Add($"{at}: unknown tendon or load pattern {F(r,"LoadPat")}.");
            foreach(string key in new[]{"JackFrom","LoadType"})
                if(Count(r,key)<0) Missing.Add($"{at}: unavailable {key}.");
            if(!Number(r,"Value",out double value) || value<=0) Issues.Add($"{at}: invalid jacking input.");
            foreach(string key in LossFields)
                if(F(r,key)=="") Missing.Add($"{at}: unavailable {key}.");
                else if(!Number(r,key,out double n) || n<0) Issues.Add($"{at}: invalid {key}.");
        }
    }
}
