using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static partial class StructuralTools
{
    internal record Member(double[] Start,double[] End);
    internal static List<Member> Geometry(string kind,int bays,double width,double height)
    {
        if (kind is not ("frame" or "truss") || bays is <1 or >100 ||
            !double.IsFinite(width*bays) || !double.IsFinite(height) || width<=0 || height<=0)
            throw new ArgumentException("Expected frame or truss, 1..100 bays and positive finite dimensions");
        double[] Node(int i,bool upper)=>[width*i,0,upper?height:0];
        List<Member> members=[];
        for(int i=0;i<=bays;i++)
        {
            members.Add(new(Node(i,false),Node(i,true)));
            if (i==bays) break;
            members.Add(new(Node(i,true),Node(i+1,true)));
            if (kind=="truss")
            {
                members.Add(new(Node(i,false),Node(i+1,false)));
                members.Add(new(Node(i,i%2==0),Node(i+1,i%2!=0)));
            }
        }
        return members;
    }

    internal static void RegisterGeneration(McpServer server,CsiBridgeCom c)
    {
        foreach(bool preview in new[]{true,false})
        {
            var props=new Dictionary<string,JsonObject>{
                ["kind"]=Str("Plane XZ structure",["frame","truss"]), ["bays"]=Int("Number of equal bays"),
                ["width"]=Num("Bay width"),["height"]=Num("Height"),["section"]=Str("Existing frame section")
            };
            if (!preview) props["approved_plan"]=Str("Preview digest confirming geometry, section, units and target");
            server.AddTool(new McpToolDef {
                Name=preview?"preview_structure":"generate_structure", Toolset="modeling",ReadOnly=preview,
                Description=(preview?"Preview":"Create and verify")+" a one-level planar frame or pin-ended truss in an empty SAP2000 model. No supports, bracing or loads. Writes are non-atomic.",
                InputSchema=SchemaBuilder.Object(props,props.Keys.ToArray()),
                Handler=a=>c.Sta.RunAsync<object?>(()=>
                {
                    string kind=(string)a["kind"]!,section=(string)a["section"]!;
                    var members=Geometry(kind,(int)a["bays"]!,(double)a["width"]!,(double)a["height"]!);
                    if (Names(c,"PointObj").Count!=0 || Names(c,"FrameObj").Count!=0 || !Names(c,"PropFrame").Contains(section))
                        throw new ArgumentException("Requires empty joint and frame inventories and an existing section");
                    bool[] start=[false,false,false,false,kind=="truss",kind=="truss"];
                    bool[] end=[false,false,false,kind=="truss",kind=="truss",kind=="truss"];
                    var plan=new {members,section,start,end,session=c.ModelSession,revision=c.ModelRevision,
                        units=c.GetPresentUnitsName()??throw new InvalidDataException("Unknown units"),model=c.ModelFile()};
                    string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(plan)));
                    if (preview) return new { plan,approved_plan=digest };
                    if ((string?)a["approved_plan"]!=digest) throw new ArgumentException("Preview the current plan and confirm its digest");
                    List<string> frames=[];
                    foreach(var m in members)
                    {
                        StaExecutor.Token.ThrowIfCancellationRequested();
                        var result=c.Checked("FrameObj.AddByCoord",new object[]{m.Start[0],0d,m.Start[2],m.End[0],0d,m.End[2],"",section});
                        string id=(string)result.Outputs["Name"]!;
                        frames.Add(id);
                        if(kind=="truss") c.Checked("FrameObj.SetReleases",new object[]{id,start,end,new double[6],new double[6]});
                        var coords=Points(c,"frame",id).Select(n=>Position(c,n)).ToArray();
                        var release=Call(c,"FrameObj.GetReleases",id);
                        bool Match(double[] x,double[] y)=>x.Zip(y).All(p=>Math.Abs(p.First-p.Second)<=1e-9*Math.Max(1,Math.Abs(p.First)));
                        bool Flags(string key,bool[] values)=>((List<object?>)release[key]!).Select(x=>Convert.ToBoolean(x)).SequenceEqual(values);
                        if (!Match(m.Start,coords[0]) || !Match(m.End,coords[1]) ||
                            (string?)Call(c,"FrameObj.GetSection",id)["PropName"]!=section ||
                            !Flags("II",start) || !Flags("JJ",end))
                            throw new InvalidDataException("Partial generation. Member verification failed for "+id);
                    }
                    if (Names(c,"FrameObj").Count!=members.Count || Names(c,"PointObj").Count!=2*((int)a["bays"]!+1))
                        throw new InvalidDataException("Unexpected generated object counts. Review model before further edits.");
                    return new { plan,frames,warning="Geometry only. Verify support, release, stability and loading assumptions before analysis." };
                })
            });
        }
    }
}
