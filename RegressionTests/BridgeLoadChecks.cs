using CSiBridge.Mcp;
using static CSiBridge.Mcp.BridgeLoadAudit;
using Row = System.Collections.Generic.Dictionary<string,object?>;

internal static class BridgeLoadChecks
{
    internal static void Run()
    {
        void Test(Action<Dictionary<string,List<Row>>> change,string? issue=null,string? missing=null)
        {
            Dictionary<string,List<Row>> tables=new() {
                [Cases]=[new(){["Case"]="M",["Type"]="LinMoving"}],
                [Lanes]=[new(){["Lane"]="L",["LaneType"]="Floating Lane Set"}],
                [Floating]=[new(){["Lane"]="L",["FLaneName"]="A",["Width"]="3,5"}],
                [Vehicles]=[new(){["VehName"]="V"}],
                [VehicleLoads]=[new(){["VehName"]="V"}],
                [Classes]=[new(){["VehClass"]="C",["VehName"]="V",["ScaleFactor"]="1"}],
                [Assign]=[new(){["Case"]="M",["AssignNum"]="1",["VehClass"]="C",["ScaleFactor"]="1",["NumLanes"]="1",["MinLoaded"]="0",["MaxLoaded"]="0"}],
                [Loaded]=[new(){["Case"]="M",["AssignNum"]="1",["Lane"]="<L>A"}],
                [Factors]=[new(){["Case"]="M",["NumberLanes"]="1",["ScaleFactor"]="1"}]
            };
            change(tables);
            var a=new BridgeLoadAudit();
            a.Moving(key=>tables[key]);
            Assert(a,issue,missing);
        }
        static void Assert(BridgeLoadAudit audit,string? issue,string? missing)
        {
            static bool Match(HashSet<string> values,string? expected) =>
                expected==null ? values.Count==0 : values.Any(v=>v.Contains(expected));
            if(!Match(audit.Issues,issue) || !Match(audit.Missing,missing))
                throw new Exception($"Expected {issue}/{missing}, got {string.Join(", ",audit.Issues.Concat(audit.Missing))}");
        }
        Test(_=>{});
        Test(t=>{ t[Lanes][0]["LaneType"]="Fixed"; t[Loaded][0]["Lane"]="L"; });
        Test(t=>t[Loaded][0]["Lane"]="X","unknown lane");
        Test(t=>t[Loaded].Add(t[Loaded][0]),"duplicate");
        Test(t=>t[Loaded][0]["AssignNum"]="2","Orphan");
        Test(t=>t[Assign][0]["VehClass"]="unknown","missing vehicle class");
        Test(t=>t[Classes][0]["VehName"]="X","vehicle reference","general vehicle loads");
        Test(t=>t[Assign][0]["MaxLoaded"]="3","lane limits");
        Test(t=>t[Factors][0]["ScaleFactor"]="NaN","scale factor");
        Test(t=>t[Factors].Clear(),missing:"multilane factors");
        Test(t=>t[Floating][0]["Width"]="0","lane width");

        Row p=new(){["X"]=0,["Y"]=0,["Z"]=0};
        Row q=new(p){["X"]=1};
        Row load=new(){["TendonName"]="T",["LoadPat"]="P",["Value"]=100,["JackFrom"]=1,["LoadType"]=1,
            ["CurvatureCoeff"]="0,15",["WobbleCoeff"]=0,["LossAnchorage"]=0,["LossShortening"]=0,
            ["LossCreep"]=0,["LossShrinkage"]=0,["LossSteelRelax"]=0};
        void Tendon(List<Row> points,List<Row> rows,string? issue=null,string? missing=null)
        {
            var a=new BridgeLoadAudit();
            a.CheckTendon("T",points,rows,["P"]);
            Assert(a,issue,missing);
        }
        Tendon([p,q],[load]);
        Tendon([p,p],[load],"coincident");
        Tendon([p,new(q){["Z"]="Infinity"}],[load],"coordinate");
        Tendon([p,q],[],missing:"no force");
        Tendon([p,q],[new(load){["LossCreep"]=null}],missing:"LossCreep");
        Tendon([p,q],[new(load){["LossSteelRelax"]=-1}],"LossSteelRelax");
        Tendon([p,q],[new(load){["LoadPat"]="X"}],"load pattern");
        Tendon([p,q],[new(load){["Value"]=0}],"jacking");
        Tendon([p,q],[new(load){["JackFrom"]=null}],missing:"JackFrom");
        Console.WriteLine("Moving load and tendon audit checks passed.");
    }
}
