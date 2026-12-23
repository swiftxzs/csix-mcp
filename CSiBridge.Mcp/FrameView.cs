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
    internal record DiagramPoint(double Fraction,double Value);
    internal record ViewOverlay(
        string Kind,
        string? CaseName,
        Dictionary<string,Chord>? DeformedChords = null,
        Dictionary<string,DiagramPoint[]>? Diagrams = null,
        Dictionary<string,double>? Ratios = null,
        double? MinValue = null,
        double? MaxValue = null,
        double? Scale = null,
        string? Summary = null);

    internal static string? TryRenderSvgForReview(CsiBridgeCom c)
    {
        try
        {
            var all=Names(c,"FrameObj");
            if(all.Count is <1 or >2000) return null;
            var units=c.GetPresentUnitsName()??"";
            var posCache=new Dictionary<string,double[]>(CI);
            double[] Pos(string j)=>posCache.TryGetValue(j,out var p)?p:posCache[j]=Position(c,j);
            var lines=new List<Chord>(all.Count);
            var used=new HashSet<string>(CI);
            foreach(var id in all)
            {
                var ends=Points(c,"frame",id);
                lines.Add(new Chord(id,Pos(ends[0]),Pos(ends[1])));
                used.Add(ends[0]); used.Add(ends[1]);
            }
            var supports=new List<double[]>();
            foreach(var j in used.Take(1000))
                if(Call(c,"PointObj.GetRestraint",j)["Value"] is List<object?> fl && fl.Any(f=>Convert.ToBoolean(f)))
                    supports.Add(Pos(j));
            return Draw(lines.ToArray(),"XZ",units,null,null,supports.ToArray());
        }
        catch { return null; }
    }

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
        string? overlayKind=(string?)args["overlay"];
        string? caseName=(string?)args["case"];
        double? userScale=(double?)args["scale"];
        if(story!=null && !c.ProductCfg.IsEtabs) throw new ArgumentException("Story filter requires ETABS.");
        if(elevation.HasValue && (!double.IsFinite(elevation.Value) || !double.IsFinite(elevTol) || elevTol<0))
            throw new ArgumentException("Specify finite elevation and nonnegative elevation_tolerance.");
        if(userScale.HasValue && (!double.IsFinite(userScale.Value) || userScale.Value<=0))
            throw new ArgumentException("Specify positive finite scale.");
        if(overlayKind is "deformed" or "M3" or "V2" or "P" && string.IsNullOrWhiteSpace(caseName))
            throw new ArgumentException($"overlay='{overlayKind}' requires a case or combination name.");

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
        var frameJoints=new Dictionary<string,(string J1,string J2)>(CI);
        var usedJoints=new HashSet<string>(CI);
        foreach(var id in ids)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var ends=Points(c,"frame",id).ToArray();
            var a=Pos(ends[0]); var b=Pos(ends[1]);
            if(elevation.HasValue && Math.Abs(a[2]-elevation.Value)>elevTol && Math.Abs(b[2]-elevation.Value)>elevTol)
                continue;
            lineList.Add(new Chord(id,a,b));
            frameJoints[id]=(ends[0],ends[1]);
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

        ViewOverlay? overlay=overlayKind==null ? null : BuildOverlay(c,overlayKind,caseName,userScale,lines,frameJoints);

        var areaArr=areas.ToArray();
        var supArr=supports.ToArray();
        string svg=Draw(lines,plane,units,highlight,areaArr,supArr,overlay);
        var payload=new Dictionary<string,object?>
        {
            ["units"]=units, ["plane"]=plane, ["frames"]=filteredIds, ["frame_count"]=filteredIds.Count,
            ["highlighted"]=highlight, ["areas_drawn"]=areaArr.Length, ["supports_drawn"]=supArr.Length,
            ["overlay"]=overlay==null ? null : new { overlay.Kind, overlay.CaseName, overlay.MinValue, overlay.MaxValue, overlay.Scale, overlay.Summary },
            ["svg"]=svg,
            ["scope"]="Global frame chords (plus optional areas, supports and post-processing overlay). Projected members can overlap.",
            ["provenance"]=c.BuildProvenance()
        };
        if(!includeImage) return payload;
        var png=RenderPng(lines,plane,units,highlight,areaArr,supArr,overlay);
        return new McpRichResult(payload,[new McpImageContent(Convert.ToBase64String(png))]);
    }

    static ViewOverlay BuildOverlay(CsiBridgeCom c,string kind,string? caseName,double? userScale,
        Chord[] lines,Dictionary<string,(string J1,string J2)> frameJoints)
    {
        if(kind=="utilization")
        {
            var ratios=new Dictionary<string,double>(CI);
            var inventory=c.Checked("DatabaseTables.GetAvailableTables").Outputs;
            var keys=CsiBridgeCom.RowsFromColumns(inventory,CsiBridgeCom.CountKey(inventory)).Select(r=>(string)r["TableKey"]!);
            foreach(string key in keys)
            {
                if(!key.Contains("Design",StringComparison.OrdinalIgnoreCase) ||
                    !(key.Contains("Summary",StringComparison.OrdinalIgnoreCase) || key.Contains("Design Forces",StringComparison.OrdinalIgnoreCase)))
                    continue;
                try
                {
                    foreach(var r in BridgeDemands.Table(c,key))
                    {
                        var frame=r.GetValueOrDefault("Frame")?.ToString() ?? r.GetValueOrDefault("UniqueName")?.ToString() ?? r.GetValueOrDefault("Label")?.ToString();
                        if(string.IsNullOrWhiteSpace(frame)) continue;
                        foreach(var col in new[]{"Ratio","DCRatio","PMMRatio","TotalRatio","ShearRatio","VMajRatio"})
                            if(r.TryGetValue(col,out var raw) && CsiBridgeTools.TryNumber(raw?.ToString()??"",out var val) && double.IsFinite(val))
                                ratios[frame]=ratios.TryGetValue(frame,out var prev)?Math.Max(prev,val):val;
                    }
                }
                catch { }
            }
            var matched=lines.Where(l=>ratios.ContainsKey(l.Name)).Select(l=>ratios[l.Name]).ToArray();
            if(matched.Length==0)
                throw new CsiError("No frame design utilization ratios found. Run design first.",CsiErrorCode.VERIFICATION_FAILED);
            double maxR=matched.Max(),minR=matched.Min();
            return new ViewOverlay("utilization",null,Ratios:ratios,MinValue:minR,MaxValue:maxR,
                Summary:FormattableString.Invariant($"Utilization {matched.Length}/{lines.Length} frames, max={maxR:F3}"));
        }

        if(!c.IsModelLocked())
            throw new CsiError($"Run analysis before plotting overlay '{kind}'.",CsiErrorCode.ANALYSIS_FAILED);

        var knownCases=Names(c,"LoadCases").ToHashSet(CI);
        var selCases=knownCases.Contains(caseName!)?new List<string>{caseName!}:new List<string>();
        var selCombos=selCases.Count==0?new List<string>{caseName!}:new List<string>();
        using var selection=OutputSelection.Use(c,selCases,selCombos);

        if(kind=="deformed")
        {
            var output=c.Checked("Results.JointDispl",new object[]{"All",2}).Outputs;
            var rows=CsiBridgeCom.RowsFromColumns(output,CsiBridgeCom.CountKey(output));
            var disp=new Dictionary<string,double[]>(CI);
            double maxMag=0;
            foreach(var r in rows)
            {
                var j=r.GetValueOrDefault("Obj")?.ToString();
                if(string.IsNullOrWhiteSpace(j)) continue;
                double[] d=[Coordinate(r.GetValueOrDefault("U1")??0),Coordinate(r.GetValueOrDefault("U2")??0),Coordinate(r.GetValueOrDefault("U3")??0)];
                double mag=Math.Sqrt(d[0]*d[0]+d[1]*d[1]+d[2]*d[2]);
                if(!disp.TryGetValue(j,out var prev) || mag>Math.Sqrt(prev[0]*prev[0]+prev[1]*prev[1]+prev[2]*prev[2]))
                    disp[j]=d;
                if(mag>maxMag) maxMag=mag;
            }
            if(disp.Count==0) throw new CsiError($"No joint displacements returned for '{caseName}'.",CsiErrorCode.VERIFICATION_FAILED);
            var pts=lines.SelectMany(l=>new[]{l.A,l.B}).ToArray();
            double span=Math.Max(1e-6,Math.Max(pts.Max(p=>p[0])-pts.Min(p=>p[0]),Math.Max(pts.Max(p=>p[1])-pts.Min(p=>p[1]),pts.Max(p=>p[2])-pts.Min(p=>p[2]))));
            double scale=userScale ?? (maxMag>1e-12 ? span*0.12/maxMag : 1.0);
            var deformed=new Dictionary<string,Chord>(CI);
            foreach(var l in lines)
            {
                var (j1,j2)=frameJoints[l.Name];
                var d1=disp.GetValueOrDefault(j1)??[0,0,0];
                var d2=disp.GetValueOrDefault(j2)??[0,0,0];
                deformed[l.Name]=new Chord(l.Name,
                    [l.A[0]+d1[0]*scale,l.A[1]+d1[1]*scale,l.A[2]+d1[2]*scale],
                    [l.B[0]+d2[0]*scale,l.B[1]+d2[1]*scale,l.B[2]+d2[2]*scale]);
            }
            return new ViewOverlay("deformed",caseName,DeformedChords:deformed,MinValue:0,MaxValue:maxMag,Scale:scale,
                Summary:FormattableString.Invariant($"Deformed ({caseName}), max |U|={maxMag:G4}, scale={scale:G4}x"));
        }

        // Force diagram: M3, V2, or P
        var forceOut=c.Checked("Results.FrameForce",new object[]{"All",2}).Outputs;
        var forceRows=CsiBridgeCom.RowsFromColumns(forceOut,CsiBridgeCom.CountKey(forceOut));
        var visibleSet=lines.Select(l=>l.Name).ToHashSet(CI);
        var byObj=forceRows.Where(r=>r.GetValueOrDefault("Obj")?.ToString() is string o && visibleSet.Contains(o))
            .GroupBy(r=>r["Obj"]!.ToString()!,CI);
        var diagrams=new Dictionary<string,DiagramPoint[]>(CI);
        double minV=double.PositiveInfinity,maxV=double.NegativeInfinity;
        var lenByName=lines.ToDictionary(l=>l.Name,l=>Math.Max(1e-9,Distance(l.A,l.B)),CI);
        foreach(var g in byObj)
        {
            double len=lenByName[g.Key];
            var bySta=g.GroupBy(r=>Math.Round(Coordinate(r.GetValueOrDefault("ObjSta")??0),6))
                .OrderBy(s=>s.Key)
                .Select(s=>{
                    double v=s.MaxBy(r=>Math.Abs(Coordinate(r.GetValueOrDefault(kind)??0))) is var pick
                        ? Coordinate(pick!.GetValueOrDefault(kind)??0) : 0;
                    if(v<minV) minV=v;
                    if(v>maxV) maxV=v;
                    return new DiagramPoint(Math.Clamp(s.Key/len,0,1),v);
                }).ToArray();
            if(bySta.Length>=2) diagrams[g.Key]=bySta;
        }
        if(diagrams.Count==0) throw new CsiError($"No frame '{kind}' results returned for '{caseName}'.",CsiErrorCode.VERIFICATION_FAILED);
        double peakAbs=Math.Max(Math.Abs(minV),Math.Abs(maxV));
        double diagScale=userScale ?? (peakAbs>1e-12 ? 52.0/peakAbs : 1.0);
        return new ViewOverlay(kind,caseName,Diagrams:diagrams,MinValue:minV,MaxValue:maxV,Scale:diagScale,
            Summary:FormattableString.Invariant($"{kind} ({caseName}), min={minV:G4}, max={maxV:G4}"));
    }

    static (int i,int j,double x,double y,double w,double h,double scale) Fit(Chord[] lines,AreaPoly[]? areas,string plane,ViewOverlay? overlay=null)
    {
        var (i,j)=plane switch {"XY"=>(0,1),"XZ"=>(0,2),"YZ"=>(1,2),_=>throw new ArgumentException("Invalid plane")};
        var points=lines.SelectMany(l=>new[]{l.A,l.B})
            .Concat(areas?.SelectMany(a=>a.Vertices)??[])
            .Concat(overlay?.DeformedChords?.Values.SelectMany(l=>new[]{l.A,l.B})??[]).ToArray();
        double x=points.Min(p=>p[i]),y=points.Min(p=>p[j]);
        double w=points.Max(p=>p[i])-x,h=points.Max(p=>p[j])-y;
        double padW=overlay?.Diagrams!=null ? 700 : 800;
        double padH=overlay?.Diagrams!=null ? 360 : 440;
        double scale=Math.Min(padW/w,padH/h);
        if(!double.IsFinite(scale)) scale=1;
        return (i,j,x,y,w,h,scale);
    }

    static string RatioHex(double? ratio) => ratio switch
    {
        null => "#868e96",
        > 1.0 => "#c92a2a",
        >= 0.7 => "#e67700",
        _ => "#2b8a3e"
    };

    static Color RatioColor(double? ratio) => ratio switch
    {
        null => Color.FromArgb(0x86,0x8e,0x96),
        > 1.0 => Color.FromArgb(0xc9,0x2a,0x2a),
        >= 0.7 => Color.FromArgb(0xe6,0x77,0x00),
        _ => Color.FromArgb(0x2b,0x8a,0x3e)
    };

    internal static string Draw(Chord[] lines,string plane,string units,HashSet<string>? highlight=null,
        AreaPoly[]? areas=null,double[][]? supports=null,ViewOverlay? overlay=null)
    {
        var (i,j,x,y,w,h,scale)=Fit(lines,areas,plane,overlay);
        double X(double[] p)=>460+(p[i]-x-w/2)*scale;
        double Y(double[] p)=>295-(p[j]-y-h/2)*scale;
        XNamespace ns="http://www.w3.org/2000/svg";
        XAttribute A(string key,object v)=>new(key,v);
        XElement Label(double left,double top,string value)=>new(ns+"text",A("x",left),A("y",top),A("fill","#153350"),value);
        string meta=$"Global {plane}   /   {units}   /   {lines.Length} frames" +
            (areas is { Length: > 0 } ? $"   /   {areas.Length} areas" : "") +
            (supports is { Length: > 0 } ? $"   /   {supports.Length} supports" : "") +
            (overlay?.Summary != null ? $"   /   {overlay.Summary}" : "");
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
        // Force diagram polygons behind frames
        if(overlay?.Diagrams is { Count: > 0 } diags && overlay.Scale is double dScale)
        {
            foreach(var l in lines)
            {
                if(!diags.TryGetValue(l.Name,out var pts) || pts.Length<2) continue;
                double x1=X(l.A),y1=Y(l.A),x2=X(l.B),y2=Y(l.B);
                double dx=x2-x1,dy=y2-y1,len=Math.Sqrt(dx*dx+dy*dy);
                if(len<1e-3) continue;
                double nx=-dy/len,ny=dx/len;
                for(int k=0;k<pts.Length-1;k++)
                {
                    double f0=pts[k].Fraction,f1=pts[k+1].Fraction;
                    double v0=pts[k].Value,v1=pts[k+1].Value;
                    double bx0=x1+dx*f0,by0=y1+dy*f0,bx1=x1+dx*f1,by1=y1+dy*f1;
                    double ox0=bx0+nx*v0*dScale,oy0=by0+ny*v0*dScale,ox1=bx1+nx*v1*dScale,oy1=by1+ny*v1*dScale;
                    string col=(v0+v1)>=0?"#1c7ed6":"#e03131";
                    string poly=FormattableString.Invariant($"{bx0:G6},{by0:G6} {ox0:G6},{oy0:G6} {ox1:G6},{oy1:G6} {bx1:G6},{by1:G6}");
                    svg.Add(new XElement(ns+"polygon",A("points",poly),A("fill",col),A("fill-opacity","0.32"),A("stroke",col),A("stroke-width","1")));
                }
            }
        }
        bool deformedMode=overlay?.DeformedChords is { Count: > 0 };
        // Highlighted members are drawn last so that crossing members cannot hide them.
        foreach(var l in lines.OrderBy(l=>highlight?.Contains(l.Name)==true))
        {
            bool marked=highlight?.Contains(l.Name)==true;
            string stroke=marked ? "#d9480f"
                : overlay?.Ratios!=null ? RatioHex(overlay.Ratios.TryGetValue(l.Name,out var rr)?rr:null)
                : deformedMode ? "#adb5bd" : "#14568b";
            var lineEl=new XElement(ns+"line",A("x1",X(l.A)),A("y1",Y(l.A)),A("x2",X(l.B)),A("y2",Y(l.B)),
                A("stroke",stroke),A("stroke-width",marked?6:(lines.Length>400?1.5:(deformedMode?1.8:3))));
            if(deformedMode && !marked) lineEl.Add(A("stroke-dasharray","5,4"));
            var g=new XElement(ns+"g",new XElement(ns+"title",l.Name),lineEl);
            if(!deformedMode && (lines.Length<=400 || marked))
                foreach(var p in new[]{l.A,l.B}) g.Add(new XElement(ns+"circle",A("cx",X(p)),A("cy",Y(p)),A("r",lines.Length>100?2.5:4),A("fill","#008779")));
            if(lines.Length<=40 || marked) g.Add(Label((X(l.A)+X(l.B))/2+7,(Y(l.A)+Y(l.B))/2-7,l.Name));
            svg.Add(g);
        }
        if(deformedMode)
        {
            foreach(var dl in overlay!.DeformedChords!.Values)
                svg.Add(new XElement(ns+"line",A("x1",X(dl.A)),A("y1",Y(dl.A)),A("x2",X(dl.B)),A("y2",Y(dl.B)),
                    A("stroke","#d9480f"),A("stroke-width",lines.Length>400?2:3.2)));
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
        AreaPoly[]? areas=null,double[][]? supports=null,ViewOverlay? overlay=null)
    {
        var (i,j,x,y,w,h,scale)=Fit(lines,areas,plane,overlay);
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
        using var posFill=new SolidBrush(Color.FromArgb(82,0x1c,0x7e,0xd6));
        using var negFill=new SolidBrush(Color.FromArgb(82,0xe0,0x31,0x31));
        using var posPen=new Pen(Color.FromArgb(0x1c,0x7e,0xd6),1f);
        using var negPen=new Pen(Color.FromArgb(0xe0,0x31,0x31),1f);
        using var ghostPen=new Pen(Color.FromArgb(0xad,0xb5,0xbd),1.8f){ DashStyle=DashStyle.Dash };
        using var framePen=new Pen(Color.FromArgb(0x14,0x56,0x8b),lines.Length>400?1.5f:3f);
        using var hiPen=new Pen(Color.FromArgb(0xd9,0x48,0x0f),5.5f);
        using var defPen=new Pen(Color.FromArgb(0xd9,0x48,0x0f),lines.Length>400?2f:3.2f);
        using var jointBrush=new SolidBrush(Color.FromArgb(0x00,0x87,0x79));
        using var supBrush=new SolidBrush(Color.FromArgb(0x2b,0x8a,0x3e));
        string meta=$"Global {plane}  /  {units}  /  {lines.Length} frames" +
            (areas is { Length: > 0 } ? $"  /  {areas.Length} areas" : "") +
            (supports is { Length: > 0 } ? $"  /  {supports.Length} supports" : "") +
            (overlay?.Summary != null ? $"  /  {overlay.Summary}" : "");
        g.DrawString(meta,font,textBrush,24,14);
        g.DrawString(FormattableString.Invariant($"{plane[0]}  {x:G6} to {x+w:G6}      {plane[1]}  {y:G6} to {y+h:G6}"),font,textBrush,24,528);
        if(areas!=null)
            foreach(var area in areas)
            {
                var pts=area.Vertices.Select(p=>new PointF(X(p),Y(p))).ToArray();
                g.FillPolygon(areaFill,pts);
                g.DrawPolygon(areaPen,pts);
            }
        if(overlay?.Diagrams is { Count: > 0 } diags && overlay.Scale is double dScale)
        {
            foreach(var l in lines)
            {
                if(!diags.TryGetValue(l.Name,out var pts) || pts.Length<2) continue;
                float x1=X(l.A),y1=Y(l.A),x2=X(l.B),y2=Y(l.B);
                float dx=x2-x1,dy=y2-y1,len=(float)Math.Sqrt(dx*dx+dy*dy);
                if(len<1e-3f) continue;
                float nx=-dy/len,ny=dx/len;
                for(int k=0;k<pts.Length-1;k++)
                {
                    float f0=(float)pts[k].Fraction,f1=(float)pts[k+1].Fraction;
                    float v0=(float)(pts[k].Value*dScale),v1=(float)(pts[k+1].Value*dScale);
                    var poly=new PointF[]{
                        new(x1+dx*f0,y1+dy*f0), new(x1+dx*f0+nx*v0,y1+dy*f0+ny*v0),
                        new(x1+dx*f1+nx*v1,y1+dy*f1+ny*v1), new(x1+dx*f1,y1+dy*f1)
                    };
                    bool pos=(pts[k].Value+pts[k+1].Value)>=0;
                    g.FillPolygon(pos?posFill:negFill,poly);
                    g.DrawPolygon(pos?posPen:negPen,poly);
                }
            }
        }
        bool deformedMode=overlay?.DeformedChords is { Count: > 0 };
        float r=lines.Length>100?2.5f:4f;
        foreach(var l in lines.OrderBy(l=>highlight?.Contains(l.Name)==true))
        {
            bool marked=highlight?.Contains(l.Name)==true;
            float x1=X(l.A),y1=Y(l.A),x2=X(l.B),y2=Y(l.B);
            if(overlay?.Ratios!=null && !marked)
            {
                using var rPen=new Pen(RatioColor(overlay.Ratios.TryGetValue(l.Name,out var rr)?rr:null),lines.Length>400?2f:3.5f);
                g.DrawLine(rPen,x1,y1,x2,y2);
            }
            else g.DrawLine(marked?hiPen:(deformedMode?ghostPen:framePen),x1,y1,x2,y2);
            if(!deformedMode && (lines.Length<=400 || marked))
            {
                g.FillEllipse(jointBrush,x1-r,y1-r,2*r,2*r);
                g.FillEllipse(jointBrush,x2-r,y2-r,2*r,2*r);
            }
            if(lines.Length<=40 || marked) g.DrawString(l.Name,font,textBrush,(x1+x2)/2+6,(y1+y2)/2-14);
        }
        if(deformedMode)
            foreach(var dl in overlay!.DeformedChords!.Values)
                g.DrawLine(defPen,X(dl.A),Y(dl.A),X(dl.B),Y(dl.B));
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
