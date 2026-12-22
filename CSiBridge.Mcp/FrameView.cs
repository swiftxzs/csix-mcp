using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CSiBridge.Mcp;

internal static partial class StructuralTools
{
    internal record Chord(string Name,double[] A,double[] B);

    static object FrameView(CsiBridgeCom c,JsonObject args,string units)
    {
        string plane=(string?)args["plane"]??"XZ";
        var all=Names(c,"FrameObj");
        var ids=args["frames"]?.AsArray().Select(n=>(string)n!).Distinct().ToList()??all;
        if(ids.Count is <1 or >200 || ids.Except(all).Any())
            throw new ArgumentException("Specify 1..200 existing frame names.");
        var lines=ids.Select(id=>{
            StaExecutor.Token.ThrowIfCancellationRequested();
            var ends=Points(c,"frame",id).ToArray();
            return new Chord(id,Position(c,ends[0]),Position(c,ends[1]));
        }).ToArray();
        var highlight=args["highlight"]?.AsArray().Select(n=>(string)n!).ToHashSet()??[];
        if(highlight.Except(ids).Any()) throw new ArgumentException("Highlight only frames in this view.");
        return new {units,plane,frames=ids,highlighted=highlight,svg=Draw(lines,plane,units,highlight),
            scope="Global frame chords only. Projected members can overlap. End-on members appear as dots.",
            provenance=c.BuildProvenance()};
    }

    internal static string Draw(Chord[] lines,string plane,string units,HashSet<string>? highlight=null)
    {
        var (i,j)=plane switch {"XY"=>(0,1),"XZ"=>(0,2),"YZ"=>(1,2),_=>throw new ArgumentException("Invalid plane")};
        var points=lines.SelectMany(l=>new[]{l.A,l.B}).ToArray();
        double x=points.Min(p=>p[i]),y=points.Min(p=>p[j]);
        double w=points.Max(p=>p[i])-x,h=points.Max(p=>p[j])-y;
        double scale=Math.Min(800/w,440/h);
        if(!double.IsFinite(scale)) scale=1;
        double X(double[] p)=>460+(p[i]-x-w/2)*scale;
        double Y(double[] p)=>295-(p[j]-y-h/2)*scale;
        XNamespace ns="http://www.w3.org/2000/svg";
        XAttribute A(string key,object v)=>new(key,v);
        XElement Label(double left,double top,string value)=>new(ns+"text",A("x",left),A("y",top),A("fill","#153350"),value);
        var svg=new XElement(ns+"svg",A("viewBox","0 0 920 560"),A("font-family","sans-serif"),A("font-size",14),
            new XElement(ns+"rect",A("width",920),A("height",560),A("fill","#f5f9fc")),
            Label(26,32,$"Global {plane}   /   {units}   /   {lines.Length} frames"),
            Label(26,542,FormattableString.Invariant($"{plane[0]}  {x:G6} to {x+w:G6}      {plane[1]}  {y:G6} to {y+h:G6}")));
        // Highlighted members are drawn last so that crossing members cannot hide them.
        foreach(var l in lines.OrderBy(l=>highlight?.Contains(l.Name)==true))
        {
            bool marked=highlight?.Contains(l.Name)==true;
            var g=new XElement(ns+"g",new XElement(ns+"title",l.Name),
                new XElement(ns+"line",A("x1",X(l.A)),A("y1",Y(l.A)),A("x2",X(l.B)),A("y2",Y(l.B)),A("stroke",marked?"#d9480f":"#14568b"),A("stroke-width",marked?6:3)));
            foreach(var p in new[]{l.A,l.B}) g.Add(new XElement(ns+"circle",A("cx",X(p)),A("cy",Y(p)),A("r",4),A("fill","#008779")));
            if(lines.Length<=40 || marked) g.Add(Label((X(l.A)+X(l.B))/2+7,(Y(l.A)+Y(l.B))/2-7,l.Name));
            svg.Add(g);
        }
        return svg.ToString(SaveOptions.DisableFormatting);
    }
}
