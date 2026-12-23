using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CSiBridge.Mcp;

internal static partial class StructuralTools
{
    internal record Chord(string Name,double[] A,double[] B);
    internal record AreaPoly(string Name,double[][] Vertices);

    static object FrameView(CsiBridgeCom c,JsonObject args,string units)
    {
        string plane=(string?)args["plane"]??"XZ";
        string? story=(string?)args["story"];
        string? group=(string?)args["group"];
        double? elevation=(double?)args["elevation"];
        double elevTol=(double?)args["elevation_tolerance"]??0.01;
        bool includeSupports=(bool?)args["include_supports"]??false;
        bool includeAreas=(bool?)args["include_areas"]??false;
        bool includeImage=(bool?)args["include_image"]??false;
        if(story!=null && !c.ProductCfg.IsEtabs) throw new ArgumentException("Story filter requires ETABS.");
        if(elevation.HasValue && (!double.IsFinite(elevation.Value) || !double.IsFinite(elevTol) || elevTol<0))
            throw new ArgumentException("Specify finite elevation and nonnegative elevation_tolerance.");

        var all=Names(c,"FrameObj");
        var ids=args["frames"]?.AsArray().Select(n=>(string)n!).Distinct().ToList()??all;
        if(args["frames"]!=null && ids.Except(all).Any())
            throw new ArgumentException("Specify existing frame names.");

        if(group!=null)
        {
            ids=ids.Where(id=>{
                StaExecutor.Token.ThrowIfCancellationRequested();
                var groups=Call(c,"FrameObj.GetGroupAssign",id).Values.OfType<List<object?>>().FirstOrDefault()??[];
                return groups.Any(g=>CI.Equals(g?.ToString(),group));
            }).ToList();
        }
        if(story!=null)
        {
            ids=ids.Where(id=>{
                StaExecutor.Token.ThrowIfCancellationRequested();
                return CI.Equals(Call(c,"FrameObj.GetLabelFromName",id)["Story"]?.ToString(),story);
            }).ToList();
        }
        if(ids.Count is <1 or >2000)
            throw new ArgumentException($"Specify or filter to 1..2000 existing frames (matched {ids.Count}).");

        var posCache=new Dictionary<string,double[]>(CI);
        double[] Pos(string joint)=>posCache.TryGetValue(joint,out var p) ? p : posCache[joint]=Position(c,joint);

        var lineList=new List<Chord>(ids.Count);
        var usedJoints=new HashSet<string>(CI);
        foreach(var id in ids)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var ends=Points(c,"frame",id).ToArray();
            var a=Pos(ends[0]); var b=Pos(ends[1]);
            if(elevation.HasValue && Math.Abs(a[2]-elevation.Value)>elevTol && Math.Abs(b[2]-elevation.Value)>elevTol)
                continue;
            lineList.Add(new Chord(id,a,b));
            usedJoints.Add(ends[0]); usedJoints.Add(ends[1]);
        }
        if(lineList.Count==0) throw new ArgumentException("No frames matched the supplied filters.");
        var lines=lineList.ToArray();
        var filteredIds=lines.Select(l=>l.Name).ToList();
        var highlight=args["highlight"]?.AsArray().Select(n=>(string)n!).ToHashSet()??[];
        if(highlight.Except(filteredIds).Any()) throw new ArgumentException("Highlight only frames in this view.");

        var areas=new List<AreaPoly>();
        if(includeAreas)
        {
            foreach(var areaId in Names(c,"AreaObj").Take(500))
            {
                StaExecutor.Token.ThrowIfCancellationRequested();
                if(group!=null)
                {
                    var ag=Call(c,"AreaObj.GetGroupAssign",areaId).Values.OfType<List<object?>>().FirstOrDefault()??[];
                    if(!ag.Any(g=>CI.Equals(g?.ToString(),group))) continue;
                }
                if(story!=null && !CI.Equals(Call(c,"AreaObj.GetLabelFromName",areaId)["Story"]?.ToString(),story)) continue;
                var pts=Points(c,"area",areaId).Select(Pos).ToArray();
                if(pts.Length<3) continue;
                if(elevation.HasValue && !pts.Any(p=>Math.Abs(p[2]-elevation.Value)<=elevTol)) continue;
                areas.Add(new AreaPoly(areaId,pts));
            }
        }

        var supports=new List<double[]>();
        if(includeSupports)
        {
            foreach(var j in usedJoints)
            {
                StaExecutor.Token.ThrowIfCancellationRequested();
                if(Call(c,"PointObj.GetRestraint",j)["Value"] is List<object?> flags && flags.Any(f=>Convert.ToBoolean(f)))
                    supports.Add(Pos(j));
            }
        }

        var areaArr=areas.ToArray();
        var supArr=supports.ToArray();
        string svg=Draw(lines,plane,units,highlight,areaArr,supArr);
        var payload=new Dictionary<string,object?>
        {
            ["units"]=units, ["plane"]=plane, ["frames"]=filteredIds, ["frame_count"]=filteredIds.Count,
            ["highlighted"]=highlight, ["areas_drawn"]=areaArr.Length, ["supports_drawn"]=supArr.Length,
            ["svg"]=svg,
            ["scope"]="Global frame chords (plus optional areas/supports). Projected members can overlap. End-on members appear as dots.",
            ["provenance"]=c.BuildProvenance()
        };
        if(!includeImage) return payload;
        var png=RenderPng(lines,plane,units,highlight,areaArr,supArr);
        return new McpRichResult(payload,[new McpImageContent(Convert.ToBase64String(png))]);
    }

    static (int i,int j,double x,double y,double w,double h,double scale) Fit(Chord[] lines,AreaPoly[]? areas,string plane)
    {
        var (i,j)=plane switch {"XY"=>(0,1),"XZ"=>(0,2),"YZ"=>(1,2),_=>throw new ArgumentException("Invalid plane")};
        var points=lines.SelectMany(l=>new[]{l.A,l.B})
            .Concat(areas?.SelectMany(a=>a.Vertices)??[]).ToArray();
        double x=points.Min(p=>p[i]),y=points.Min(p=>p[j]);
        double w=points.Max(p=>p[i])-x,h=points.Max(p=>p[j])-y;
        double scale=Math.Min(800/w,440/h);
        if(!double.IsFinite(scale)) scale=1;
        return (i,j,x,y,w,h,scale);
    }

    internal static string Draw(Chord[] lines,string plane,string units,HashSet<string>? highlight=null,
        AreaPoly[]? areas=null,double[][]? supports=null)
    {
        var (i,j,x,y,w,h,scale)=Fit(lines,areas,plane);
        double X(double[] p)=>460+(p[i]-x-w/2)*scale;
        double Y(double[] p)=>295-(p[j]-y-h/2)*scale;
        XNamespace ns="http://www.w3.org/2000/svg";
        XAttribute A(string key,object v)=>new(key,v);
        XElement Label(double left,double top,string value)=>new(ns+"text",A("x",left),A("y",top),A("fill","#153350"),value);
        string meta=$"Global {plane}   /   {units}   /   {lines.Length} frames" +
            (areas is { Length: > 0 } ? $"   /   {areas.Length} areas" : "") +
            (supports is { Length: > 0 } ? $"   /   {supports.Length} supports" : "");
        var svg=new XElement(ns+"svg",A("viewBox","0 0 920 560"),A("font-family","sans-serif"),A("font-size",14),
            new XElement(ns+"rect",A("width",920),A("height",560),A("fill","#f5f9fc")),
            Label(26,32,meta),
            Label(26,542,FormattableString.Invariant($"{plane[0]}  {x:G6} to {x+w:G6}      {plane[1]}  {y:G6} to {y+h:G6}")));
        if(areas!=null)
            foreach(var area in areas)
            {
                var pts=string.Join(" ",area.Vertices.Select(p=>FormattableString.Invariant($"{X(p):G6},{Y(p):G6}")));
                svg.Add(new XElement(ns+"polygon",A("points",pts),A("fill","#74c0fc"),A("fill-opacity","0.22"),A("stroke","#4dabf7"),A("stroke-width","1"),
                    new XElement(ns+"title",area.Name)));
            }
        // Highlighted members are drawn last so that crossing members cannot hide them.
        foreach(var l in lines.OrderBy(l=>highlight?.Contains(l.Name)==true))
        {
            bool marked=highlight?.Contains(l.Name)==true;
            var g=new XElement(ns+"g",new XElement(ns+"title",l.Name),
                new XElement(ns+"line",A("x1",X(l.A)),A("y1",Y(l.A)),A("x2",X(l.B)),A("y2",Y(l.B)),
                    A("stroke",marked?"#d9480f":"#14568b"),A("stroke-width",marked?6:(lines.Length>400?1.5:3))));
            if(lines.Length<=400 || marked)
                foreach(var p in new[]{l.A,l.B}) g.Add(new XElement(ns+"circle",A("cx",X(p)),A("cy",Y(p)),A("r",lines.Length>100?2.5:4),A("fill","#008779")));
            if(lines.Length<=40 || marked) g.Add(Label((X(l.A)+X(l.B))/2+7,(Y(l.A)+Y(l.B))/2-7,l.Name));
            svg.Add(g);
        }
        if(supports!=null)
            foreach(var p in supports)
            {
                double sx=X(p),sy=Y(p);
                svg.Add(new XElement(ns+"polygon",A("points",FormattableString.Invariant($"{sx:G6},{sy:G6} {sx-7:G6},{sy+12:G6} {sx+7:G6},{sy+12:G6}")),
                    A("fill","#2b8a3e"),A("stroke","#1b4332"),A("stroke-width","1.2")));
            }
        return svg.ToString(SaveOptions.DisableFormatting);
    }

    internal static byte[] RenderPng(Chord[] lines,string plane,string units,HashSet<string>? highlight=null,
        AreaPoly[]? areas=null,double[][]? supports=null)
    {
        var (i,j,x,y,w,h,scale)=Fit(lines,areas,plane);
        float X(double[] p)=>(float)(460+(p[i]-x-w/2)*scale);
        float Y(double[] p)=>(float)(295-(p[j]-y-h/2)*scale);
        using var bmp=new Bitmap(920,560);
        using var g=Graphics.FromImage(bmp);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(0xf5,0xf9,0xfc));
        using var font=new Font("Segoe UI",10.5f);
        using var textBrush=new SolidBrush(Color.FromArgb(0x15,0x33,0x50));
        using var areaFill=new SolidBrush(Color.FromArgb(56,0x74,0xc0,0xfc));
        using var areaPen=new Pen(Color.FromArgb(0x4d,0xab,0xf7),1f);
        using var framePen=new Pen(Color.FromArgb(0x14,0x56,0x8b),lines.Length>400?1.5f:3f);
        using var hiPen=new Pen(Color.FromArgb(0xd9,0x48,0x0f),5.5f);
        using var jointBrush=new SolidBrush(Color.FromArgb(0x00,0x87,0x79));
        using var supBrush=new SolidBrush(Color.FromArgb(0x2b,0x8a,0x3e));
        string meta=$"Global {plane}  /  {units}  /  {lines.Length} frames" +
            (areas is { Length: > 0 } ? $"  /  {areas.Length} areas" : "") +
            (supports is { Length: > 0 } ? $"  /  {supports.Length} supports" : "");
        g.DrawString(meta,font,textBrush,24,14);
        g.DrawString(FormattableString.Invariant($"{plane[0]}  {x:G6} to {x+w:G6}      {plane[1]}  {y:G6} to {y+h:G6}"),font,textBrush,24,528);
        if(areas!=null)
            foreach(var area in areas)
            {
                var pts=area.Vertices.Select(p=>new PointF(X(p),Y(p))).ToArray();
                g.FillPolygon(areaFill,pts);
                g.DrawPolygon(areaPen,pts);
            }
        float r=lines.Length>100?2.5f:4f;
        foreach(var l in lines.OrderBy(l=>highlight?.Contains(l.Name)==true))
        {
            bool marked=highlight?.Contains(l.Name)==true;
            float x1=X(l.A),y1=Y(l.A),x2=X(l.B),y2=Y(l.B);
            g.DrawLine(marked?hiPen:framePen,x1,y1,x2,y2);
            if(lines.Length<=400 || marked)
            {
                g.FillEllipse(jointBrush,x1-r,y1-r,2*r,2*r);
                g.FillEllipse(jointBrush,x2-r,y2-r,2*r,2*r);
            }
            if(lines.Length<=40 || marked) g.DrawString(l.Name,font,textBrush,(x1+x2)/2+6,(y1+y2)/2-14);
        }
        if(supports!=null)
            foreach(var p in supports)
            {
                float sx=X(p),sy=Y(p);
                g.FillPolygon(supBrush,[new PointF(sx,sy),new PointF(sx-7,sy+12),new PointF(sx+7,sy+12)]);
            }
        using var ms=new MemoryStream();
        bmp.Save(ms,ImageFormat.Png);
        return ms.ToArray();
    }
}
