using System.Globalization;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

internal static class StageAudit
{
    const string Definitions = "Case - Static 5 - Nonlinear Stage Definitions";
    const string Data = "Case - Static 6 - Nonlinear Stage Data";
    static string F(Row row,string key) => row.GetValueOrDefault(key)?.ToString()?.Trim() ?? "";
    static int Stage(Row r) => int.TryParse(F(r,"Stage"),out int n) ? n : 0;
    static bool Number(string value,out double n) =>
        double.TryParse(value.Replace(',', '.'),NumberStyles.Float,CultureInfo.InvariantCulture,out n) && double.IsFinite(n);

    internal static Row Read(CsiBridgeCom c,string name)
    {
        if (!Engineering.Names(c,"BridgeModeler_1.BridgeObject.GetNameList").Contains(name))
            throw new ArgumentException("Expected an exact bridge object name.");
        var demands = BridgeDemands.Inspect(c,name,false);
        var errors = (HashSet<string>)demands["issues"]!;
        var cases = BridgeDemands.Table(c,"Load Case Definitions");
        List<Row> ReadStage(string key)
        {
            try { return BridgeDemands.Table(c,key); }
            catch(CsiError ex) { errors.Add($"{key} unavailable: {ex.Message}"); return []; }
        }
        var defs = ReadStage(Definitions);
        var ops = ReadStage(Data);
        var groups = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        var available = Engineering.Names(c,"GroupDef.GetNameList").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string group in ops.Select(r=>F(r,"ObjName")).Distinct(StringComparer.OrdinalIgnoreCase).Where(available.Contains))
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var values = c.Checked("GroupDef.GetAssignments",new object[]{group}).Outputs;
            if (CsiBridgeCom.Pick(values,"ObjectType") is not List<object?> types ||
                CsiBridgeCom.Pick(values,"ObjectName") is not List<object?> names ||
                types.Count != names.Count || names.Count != Convert.ToInt32(CsiBridgeCom.Pick(values,"NumberItems")))
            {
                errors.Add($"Cannot verify membership of {group}.");
                continue;
            }
            groups[group] = types.Zip(names,(t,n)=>$"{t}:{n}").Distinct().ToArray();
        }
        var report = Check(cases,defs,ops,groups,Engineering.Names(c,"LoadPatterns.GetNameList").ToHashSet(StringComparer.OrdinalIgnoreCase),errors,
            (Dictionary<string,string[]>)demands["combination_cases"]!, (Row[])demands["demand_sets"]!);
        report["bridge"] = name;
        report["provenance"] = c.BuildProvenance();
        return report;
    }

    internal static Row Check(List<Row> cases,List<Row> defs,List<Row> ops,Dictionary<string,string[]> groups,
        HashSet<string> patterns,HashSet<string> issues,Dictionary<string,string[]> dependencies,Row[] demands)
    {
        // CSI can return one all-blank record for an empty display table.
        static bool Blank(Row row) => row.Values.All(v=>string.IsNullOrWhiteSpace(v?.ToString()));
        if (defs is [var onlyDef] && Blank(onlyDef)) defs = [];
        if (ops is [var onlyOp] && Blank(onlyOp)) ops = [];
        var warnings = new HashSet<string>();
        var staged = cases.Where(r=>F(r,"Type")=="StagedConst").ToLookup(r=>F(r,"Case"));
        var definitions = defs.ToLookup(r=>F(r,"Case"));
        var actions = ops.Select((r,i)=>(r,row:i+1)).ToLookup(x=>F(x.r,"Case"));
        if (staged.Count==0) issues.Add("No staged construction cases visible.");
        foreach (var id in definitions.Select(g=>g.Key).Concat(actions.Select(g=>g.Key)).Distinct())
            if (!staged.Contains(id)) issues.Add($"Unknown staged case: {id}.");
        var states = new Dictionary<string,HashSet<string>>();
        var visiting = new HashSet<string>();
        foreach (var g in staged) Visit(g.Key);

        HashSet<string> Visit(string id)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            if (states.TryGetValue(id,out var cached)) return cached;
            if (visiting.Count>=64 || !visiting.Add(id))
            {
                issues.Add($"{id}: cyclic or excessively deep initial case dependency.");
                return [];
            }
            var c = staged[id].First();
            if (id=="" || staged[id].Count()!=1) issues.Add($"{id}: invalid or duplicate case.");
            var parent = F(c,"BaseCase");
            HashSet<string> active = [];
            if (parent!="")
            {
                if (!staged.Contains(parent)) issues.Add($"{id}: missing or unsupported base case {parent}.");
                else active.UnionWith(Visit(parent));
            }
            else if (F(c,"InitialCond")!="Zero") issues.Add($"{id}: unresolved initial condition.");
            if (F(c,"RunCase")=="No") issues.Add($"{id}: case disabled.");
            var stages = new HashSet<int>();
            int next=1;
            foreach (var d in definitions[id])
            {
                int n=Stage(d);
                if (!stages.Add(n) || n!=next) issues.Add($"{id}: expected stage {next}, found {F(d,"Stage")}.");
                next++;
                if (!Number(F(d,"Duration"),out double time) || time<0) issues.Add($"{id}/{n}: invalid duration.");
            }
            if (stages.Count==0 || !actions[id].Any()) issues.Add($"{id}: missing stages or operations.");
            int last=0;
            HashSet<string> added = [];
            foreach(var (r,row) in actions[id])
            {
                int n=Stage(r);
                string op=F(r,"Operation"), group=F(r,"ObjName"), at=$"{id}/{n} data row {row} ({group})";
                if (!stages.Contains(n) || n<last) issues.Add($"{at}: undefined or out-of-order stage.");
                if (last!=n) added.Clear();
                last=n;
                bool load=op is "Load Objects" or "Load Objects If Added";
                if (load)
                {
                    if (!F(r,"LoadType").Equals("Load pattern",StringComparison.OrdinalIgnoreCase) || !patterns.Contains(F(r,"LoadName")))
                        issues.Add($"{at}: missing or unsupported load {F(r,"LoadName")}.");
                    if (!Number(F(r,"LoadSF"),out double factor) || factor==0) issues.Add($"{at}: invalid or zero load factor.");
                }
                if (F(r,"ObjType")!="Group" || !groups.TryGetValue(group,out var members) || members.Length==0)
                {
                    issues.Add($"{at}: unsupported object or missing/empty group.");
                    continue;
                }
                if (op=="Add Structure")
                {
                    if (F(r,"Age")!="" && (!Number(F(r,"Age"),out double age) || age<0)) issues.Add($"{at}: invalid age.");
                    if (members.Any(active.Contains)) issues.Add($"{at}: repeated activation.");
                    active.UnionWith(members);
                    added.UnionWith(members);
                }
                else if (op=="Remove Structure")
                {
                    if (!members.All(active.Contains)) issues.Add($"{at}: removal before activation.");
                    active.ExceptWith(members);
                    added.ExceptWith(members);
                }
                else if (load)
                {
                    if (active.Count==0) issues.Add($"{at}: load before activation.");
                    else if (op=="Load Objects If Added" && !members.Any(added.Contains))
                        warnings.Add($"{at}: no group members were added in this stage.");
                    else if (!members.Any(active.Contains))
                        issues.Add($"{at}: load on an inactive group.");
                }
                else issues.Add($"{at}: unsupported operation {op}.");
            }
            visiting.Remove(id);
            return states[id]=active;
        }

        var steel = new Dictionary<string,string[]>();
        foreach(var d in demands.Where(r=>F(r,"DmndSet") is "Mdnc Combo" or "Mdc Combo"))
        {
            string label=F(d,"DmndSet"), combo=F(d,"Combo");
            var leaves=dependencies.GetValueOrDefault(combo) ?? [];
            steel[combo]=leaves;
            if (leaves.Length==0) issues.Add($"{label}: unresolved combination {combo}.");
            foreach(string leaf in leaves)
            {
                string action=staged[leaf].Select(r=>F(r,"DesignAct")).FirstOrDefault() ?? "";
                if (action=="" || (label=="Mdnc Combo" ? action!="Non-Composite" : action is not ("Long-Term Composite" or "Short-Term Composite" or "Composite")))
                    issues.Add($"{label}/{combo}: check staged case {leaf} and design action '{action}'.");
            }
        }
        return new Row { ["checks_passed"]=issues.Count==0, ["issues"]=issues, ["warnings"]=warnings,
            ["stages"]=defs.Count, ["operations"]=ops.Count, ["cases"]=staged.Select(g=>g.Key).ToArray(),
            ["steel_dependencies"]=steel, ["tables"]=new[]{"Load Case Definitions",Definitions,Data},
            ["scope"]="Visible model stages, group operations and selected bridge demands. Review warnings separately. No analysis, load-transfer or design verdict." };
    }
}
