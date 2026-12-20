using CSiBridge.Mcp;
using Row = System.Collections.Generic.Dictionary<string,object?>;

internal static class SapChecks
{
    internal static void Run()
    {
        static Row Sample(double step,string name="P",string obj="J",string type="Step") => new()
        {
            ["LoadCase"]=name,["StepType"]=type,["StepNum"]=step,["Obj"]=obj,
            ["U1"]=step,["U2"]=0,["U3"]=0,["FX"]=-step,["FY"]=0,["FZ"]=0
        };
        static void Reject(Action action)
        {
            try { action(); }
            catch(InvalidDataException) { return; }
            throw new Exception("Accepted inconsistent native results");
        }
        if(SapDiagnostics.HasCombination(new() { ["ComboName"]=null,["Ratio"]=0 }) ||
           !SapDiagnostics.HasCombination(new() { ["PMMCombo"]="C1" }))
            throw new Exception("Design summary combination mismatch");
        List<Row> rows=[Sample(0),Sample(1)];
        if(SapDiagnostics.Pair(rows,rows,"P","J").Length!=2) throw new Exception("Lost pushover steps");
        foreach(var bad in new[]{Sample(0),Sample(-1),Sample(double.NaN),Sample(1,"Q"),Sample(1,obj:"K"),Sample(1,type:"Max")})
            Reject(()=>SapDiagnostics.Pair([Sample(0),bad],rows,"P","J"));
        Reject(()=>SapDiagnostics.Pair(rows,[Sample(0),Sample(2)],"P","J"));
        Reject(()=>SapDiagnostics.Pair(rows,[Sample(0)],"P","J"));
        Reject(()=>SapDiagnostics.Validate([],"P","Mode"));
        Reject(()=>SapDiagnostics.Validate(rows,"P","Time","J"));
        SapDiagnostics.Validate([Sample(0,type:"Time"),Sample(.01,type:"Time")],"P","Time","J");
        foreach(var (c,t,expected) in new[]{(true,true,"both_limits_zero"),(false,true,"compression_only"),
            (true,false,"tension_only"),(false,false,"no_zero_limit")})
        {
            Row limits=new() { ["LimitCompressionExists"]=c,["LimitTensionExists"]=t,["LimitCompression"]=0,["LimitTension"]=0 };
            if(SapDiagnostics.Behavior(limits)!=expected) throw new Exception("Unexpected axial behavior");
        }
    }
}
