using CSiBridge.Mcp;
using Row = System.Collections.Generic.Dictionary<string,object?>;

internal static class StageChecks
{
    internal static void Run()
    {
        Row Case(string name,string parent="") => new() { ["Case"]=name, ["Type"]="StagedConst",
            ["InitialCond"]=parent==""?"Zero":"Continue", ["BaseCase"]=parent, ["DesignAct"]="Non-Composite" };
        Row Def(string name,string n) => new() { ["Case"]=name,["Stage"]=n,["Duration"]="0,5" };
        Row Op(string op,string group="deck",string n="1",string name="A") => new() {
            ["Case"]=name,["Stage"]=n,["ObjType"]="Group",["ObjName"]=group,["Operation"]=op,
            ["LoadType"]="Load pattern",["LoadName"]="DEAD",["LoadSF"]="-0,5" };
        Dictionary<string,string[]> groups=new() { ["deck"]=["2:a","2:b"],["edge"]=["2:b"] };
        Row add=Op("Add Structure"), load=Op("Load Objects","edge"), remove=Op("Remove Structure","edge");
        void Expect(string? message,List<Row> ops,List<Row>? defs=null,List<Row>? cases=null,string? steel=null)
        {
            HashSet<string> issues=[];
            Row[] sets=steel==null?[]:[new() { ["DmndSet"]=steel,["Combo"]="steel" }];
            var result=StageAudit.Check(cases??[Case("A")],defs??[Def("A","1")],ops,groups,["DEAD"],issues,
                new() { ["steel"]=["A"] },sets);
            if ((bool)result["checks_passed"]! != (message==null) || message!=null && !issues.Any(e=>e.Contains(message)))
                throw new Exception($"Stage audit expected {message??"success"}: {string.Join(", ",issues)}");
        }
        Expect(null,[add,load,remove],steel:"Mdnc Combo");
        Expect(null,[Op("Load Objects","edge","1","B"),add],[Def("A","1"),Def("B","1")],[Case("B","A"),Case("A")]);
        Expect("cyclic",[add],cases:[Case("A","A")]);
        Expect("base case",[add],cases:[Case("A","missing")]);
        Expect("expected stage",[add],[Def("A","1"),Def("A","3")]);
        Expect("out-of-order",[Op("Add Structure","deck","2"),load],[Def("A","1"),Def("A","2")]);
        Expect("invalid duration",[add],[new(Def("A","1")) { ["Duration"]="NaN" }]);
        Expect("load before activation",[load,add]);
        Expect("removal before activation",[remove,add]);
        Expect("repeated activation",[add,Op("Add Structure","edge")]);
        Expect("missing/empty group",[Op("Add Structure","unknown")]);
        Expect("unsupported operation",[Op("unknown")]);
        Expect("unsupported load",[add,new(load){["LoadName"]="missing"}]);
        Expect("load factor",[add,new(load){["LoadSF"]="Infinity"}]);
        Expect("design action",[add],steel:"Mdc Combo");
        Expect("inactive group",[add,remove,load]);
        Expect("No staged",[],[],[]);
        var blank=StageAudit.Check([], [new() { ["Case"]=null }], [new()], [], [], [], [], []);
        if ((int)blank["stages"]! != 0 || (int)blank["operations"]! != 0)
            throw new Exception("Empty CSI rows counted as stages");
        Console.WriteLine("Stage sequence, group membership, load and steel dependency checks passed.");
    }
}
