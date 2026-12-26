using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static partial class StructuralTools
{
    static void Spatial(McpServer server, CsiBridgeCom c)
    {
        void Read(string name, string description, JsonObject schema, Func<JsonObject,object> run) =>
            server.AddTool(new McpToolDef { Name=name, Description=description, InputSchema=schema,
                ReadOnly=true, Idempotent=true, Toolset="inspection", Handler=a=>c.Sta.RunAsync<object?>(()=>run(a)) });
        string Units() => c.GetPresentUnitsName() ?? throw new InvalidDataException("Unknown display units");
        Read("render_frame_view","Orthographic SVG (and optional PNG image) of frame centerlines from model coordinates. Supports story, group, elevation filters, areas, supports, and deformed/force/utilization overlays. Leaves the desktop and selection unchanged.",
            SchemaBuilder.Object(new() { ["plane"]=Str("Projection",["XY","XZ","YZ"],"XZ"),
                ["frames"]=ArrayOf("string","Up to 2000 exact frame IDs. Omit for all within the limit."),
                ["highlight"]=ArrayOf("string","Frame IDs to emphasize in the drawing. The desktop selection is unchanged."),
                ["story"]=Str("ETABS story filter"),
                ["group"]=Str("CSI group filter"),
                ["elevation"]=Num("Filter frames with at least one end near this global Z elevation"),
                ["elevation_tolerance"]=Num("Z tolerance for elevation filter in present units",0.01),
                ["include_supports"]=Bool("Draw restraint markers on displayed joints",false),
                ["include_areas"]=Bool("Draw area/slab/wall outlines behind frames (up to 500 areas)",false),
                ["overlay"]=Str("Optional post-processing overlay",["deformed","M3","V2","P","utilization"]),
                ["case"]=Str("Load case or combination name (required for deformed, M3, V2 or P overlay)"),
                ["scale"]=Num("Optional visual scale multiplier for deformed shape or force diagram"),
                ["include_image"]=Bool("Also return a raster PNG as an MCP image content block",false) }),
            a=>FrameView(c,a,Units()));
        Read("get_selection","Current desktop COM selection with native type IDs and names.",SchemaBuilder.Object(),
            _=>new { selection=Selection(c),provenance=c.BuildProvenance() });
        server.AddTool(new McpToolDef {
            Name="select_objects", Toolset="inspection",
            Description="Select or deselect named frames in the specified desktop COM model session, leaving other objects unchanged.",
            InputSchema=SchemaBuilder.Object(new() { ["frames"]=ArrayOf("string","Exact frame names"),
                ["model_session"]=Str("From get_selection provenance"),["selected"]=Bool("Select or deselect",true) },
                ["frames","model_session"]),
            Handler=a=>c.Sta.RunAsync<object?>(()=>SelectFrames(c,a))
        });
        Read("get_model_profile","Compact inventory and gateway analysis state.",SchemaBuilder.Object(), _=>new
        {
            units=Units(), points=Names(c,"PointObj").Count, frames=Names(c,"FrameObj").Count,
            areas=Names(c,"AreaObj").Count, load_cases=Names(c,"LoadCases").Count,
            locked=c.IsModelLocked(), analyzed_in_session=c.AnalyzedRevision==c.ModelRevision, provenance=c.BuildProvenance()
        });
        Read("inspect_model_region","Global display units. Includes boundary contacts and crossing straight frame centerlines. Areas use defining joints only.",
            SchemaBuilder.Object(new() { ["bounds"]=ArrayOf("number","xmin,ymin,zmin,xmax,ymax,zmax"),
                ["kind"]=Str("Object type",["point","frame","area"],"frame"),["cursor"]=Int("Offset",0),["limit"]=Int("Scan size",100) },["bounds"]),
            a=>a["bounds"]==null ? throw new ArgumentException("Missing bounds") : Query(c,a,false,true));
        Read("measure_distance","Closest points on joints or finite straight frame centerlines in global display units.",
            SchemaBuilder.Object(new() { ["first"]=Str("Name"), ["second"]=Str("Name"),
                ["first_kind"]=Str("Type",["point","frame"],"point"),["second_kind"]=Str("Type",["point","frame"],"point") },["first","second"]), a=>
        {
            double[][] Segment(string key)
            {
                var kind=(string?)a[key+"_kind"] ?? "point";
                if (kind is not ("point" or "frame")) throw new ArgumentException("Expected point or frame");
                return Points(c,kind,(string)a[key]!).Select(n=>Position(c,n)).ToArray();
            }
            var x=Segment("first");
            var y=Segment("second");
            var (distance,first,second)=Closest(x[0],x[^1],y[0],y[^1]);
            return new { units=Units(),distance,first,second,provenance=c.BuildProvenance() };
        });
        Read("group_by_elevation","Inferred joint groups anchored to the lowest Z of each group. Does not assign stories.",
            SchemaBuilder.Object(new(){ ["tolerance"]=Num("Absolute Z range in present length units") },["tolerance"]), a=>
        {
            var tolerance=(double)a["tolerance"]!;
            var groups=Elevations(Names(c,"PointObj").Select(n=>(n,Position(c,n)[2])),tolerance);
            return new { units=Units(), tolerance,groups,provenance=c.BuildProvenance() };
        });
        Read("material_takeoff","Gross straight frame quantities, one row per object. Excludes area and solid objects, openings and end offsets. Reports collinear overlaps and net length separately.",
            SchemaBuilder.Object(new() { ["inspect_openings"]=Bool("Count opening flags among excluded areas",false) }),
            a=>Takeoff(c,Units(),(bool?)a["inspect_openings"]??false));
    }

    internal record Selected(int Type,string Name);
    static HashSet<Selected> Selection(CsiBridgeCom c)
    {
        if (c.TransportMode!="out-of-proc-com") throw new NotSupportedException("Selection requires desktop COM");
        var response=c.Checked("SelectObj.GetSelected").Outputs;
        var rows=CsiBridgeCom.RowsFromColumns(response,"NumberItems");
        return rows.Select(r=>new Selected(Convert.ToInt32(r["ObjectType"],System.Globalization.CultureInfo.InvariantCulture),(string)r["ObjectName"]!)).ToHashSet();
    }

    static object SelectFrames(CsiBridgeCom c,JsonObject a)
    {
        if (!Guid.TryParse((string?)a["model_session"],out var id) || id!=c.ModelSession)
            throw new ArgumentException("Selection belongs to a different model session");
        var before=Selection(c);
        bool select=(bool?)a["selected"]??true;
        var frames=a["frames"]!.AsArray().Select(n=>(string)n!).Distinct().ToArray();
        if (frames.Length is <1 or >500 || frames.Except(Names(c,"FrameObj")).Any())
            throw new ArgumentException("Specify 1..500 existing frame names");
        var expected=new HashSet<Selected>(before);
        var changed=new List<string>();
        void Set(string frame,bool value)=>c.Checked("FrameObj.SetSelected",new object[]{frame,value});
        try
        {
            foreach(string frame in frames)
            {
                var item=new Selected(2,frame);
                if (before.Contains(item)==select) continue;
                if (select) expected.Add(item); else expected.Remove(item);
                changed.Add(frame);
                Set(frame,select);
            }
            if (!Selection(c).SetEquals(expected)) throw new InvalidDataException("Selection read-back differed");
            return new {before,selection=expected,changed,provenance=c.BuildProvenance()};
        }
        catch(Exception cause)
        {
            var failures=new List<Exception>();
            bool restored=false;
            StaExecutor.Cleanup(()=>
            {
                foreach(string frame in changed)
                    try { Set(frame,!select); } catch(Exception e) { failures.Add(e); }
                restored=Selection(c).SetEquals(before);
            });
            if (failures.Count!=0 || !restored)
                throw new AggregateException("Selection restoration unverified. Inspect the desktop selection.", [cause,..failures]);
            throw;
        }
    }

    internal static bool Intersects(double[] a,double[] b,double[] box)
    {
        double start=0,end=1;
        for(int i=0;i<3;i++)
        {
            double d=b[i]-a[i];
            if(d==0) { if(a[i]<box[i] || a[i]>box[i+3]) return false; continue; }
            double x=(box[i]-a[i])/d,y=(box[i+3]-a[i])/d;
            start=Math.Max(start,Math.Min(x,y));
            end=Math.Min(end,Math.Max(x,y));
        }
        return start<=end;
    }

    internal static (double distance,double[] first,double[] second) Closest(double[] a,double[] b,double[] c,double[] d)
    {
        static double[] Sub(double[] x,double[] y)=>x.Zip(y,(p,q)=>p-q).ToArray();
        static double Dot(double[] x,double[] y)=>x.Zip(y,(p,q)=>p*q).Sum();
        static double[] At(double[] x,double[] v,double t)=>x.Zip(v,(p,q)=>p+q*t).ToArray();
        var u=Sub(b,a);
        var v=Sub(d,c);
        var w=Sub(a,c);
        double uu=Dot(u,u),uv=Dot(u,v),vv=Dot(v,v),uw=Dot(u,w),vw=Dot(v,w);
        double det=uu*vv-uv*uv;
        // Minimize on each boundary as well as the unconstrained stationary point.
        List<(double s,double t)> candidates=[(0,0)];
        if (vv>0) { candidates.Add((0,vw/vv)); candidates.Add((1,(vw+uv)/vv)); }
        if (uu>0) { candidates.Add((-uw/uu,0)); candidates.Add(((uv-uw)/uu,1)); }
        if (det>0) candidates.Add(((uv*vw-vv*uw)/det,(uu*vw-uv*uw)/det));
        return candidates.Select(pair=>
        {
            var p=At(a,u,Math.Clamp(pair.s,0,1));
            var q=At(c,v,Math.Clamp(pair.t,0,1));
            var delta=Sub(p,q);
            return (Math.Sqrt(Dot(delta,delta)),p,q);
        }).MinBy(r=>r.Item1);
    }

    internal record Elevation(double Z,List<string> Joints);
    internal static List<Elevation> Elevations(IEnumerable<(string name,double z)> nodes,double tolerance)
    {
        if (!double.IsFinite(tolerance) || tolerance<0) throw new ArgumentException("Expected nonnegative tolerance");
        List<Elevation> groups=[];
        foreach(var (name,z) in nodes.OrderBy(x=>x.z).ThenBy(x=>x.name,StringComparer.Ordinal))
        {
            if(groups.Count==0 || z-groups[^1].Z>tolerance) groups.Add(new(z,[]));
            groups[^1].Joints.Add(name);
        }
        return groups;
    }

    internal static (string,string) EndpointKey(string a,string b) =>
        string.CompareOrdinal(a,b)<=0 ? (a,b) : (b,a);

    internal static object TakeoffForEquilibrium(CsiBridgeCom c, string units) => Takeoff(c, units, false);

    static object Takeoff(CsiBridgeCom c,string units,bool inspectOpenings)
    {
        var rows=new List<object>();
        var groups=new List<(string? material,string? section,double length,double? volume,double? weight)>();
        var seen=new Dictionary<(string,string),string>();
        var chords=new List<Chord>();
        double totalLength=0,knownVolume=0,knownWeight=0;
        int incomplete=0;
        var frameNames=Names(c,"FrameObj");
        int frameIdx=0;
        foreach(var name in frameNames)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            if(++frameIdx==1 || frameIdx%200==0 || frameIdx==frameNames.Count)
                McpServer.ReportProgress(frameIdx,Math.Max(1,frameNames.Count),$"Measuring frame {frameIdx}/{frameNames.Count}");
            var joints=Points(c,"frame",name);
            var key=EndpointKey(joints[0],joints[1]);
            string? same_endpoints_as=seen.GetValueOrDefault(key);
            seen.TryAdd(key,name);
            var ends=joints.Select(n=>Position(c,n)).ToArray();
            Dictionary<string,object?>? offsets=null;
            string? offset_warning=null;
            try { offsets=Call(c,"FrameObj.GetEndLengthOffset",name); }
            catch(CsiError e) { offset_warning=e.Message; }
            double length=Closest(ends[0],ends[0],ends[1],ends[1]).distance;
            chords.Add(new(name,ends[0],ends[1]));
            totalLength+=length;
            string? section=null,material=null,warning=null;
            double? volume=null,weight=null,density=null;
            try
            {
                section=(string)Call(c,"FrameObj.GetSection",name)["PropName"]!;
                var prop=Call(c,"PropFrame.GetSectProps",section);
                double area=Coordinate(prop["Area"]);
                if(area<=0) throw new InvalidDataException("No positive gross area");
                volume=area*length;
                knownVolume+=volume.Value;
                material=Call(c,"PropFrame.GetMaterial",section)["MatProp"] as string;
                if(string.IsNullOrWhiteSpace(material)) throw new InvalidDataException("No section material");
                var value=Coordinate(Call(c,"PropMaterial.GetWeightAndMass",material)["W"]);
                if(value<=0) throw new InvalidDataException("No positive unit weight");
                density=value;
                weight=volume*value;
                knownWeight+=weight.Value;
            }
            catch(Exception e) when (e is CsiError or KeyNotFoundException or InvalidDataException or InvalidOperationException)
            { warning=e.Message; incomplete++; }
            groups.Add((material,section,length,volume,weight));
            rows.Add(new {name,section,material,length,volume,weight_per_volume=density,estimated_weight=weight,
                warning,same_endpoints_as,offsets,offset_warning});
        }
        var areas=Names(c,"AreaObj");
        int openings=0,unknown=0;
        if(inspectOpenings)
            foreach(string area in areas)
            {
                StaExecutor.Token.ThrowIfCancellationRequested();
                try
                {
                    if(Call(c,"AreaObj.GetOpening",area).GetValueOrDefault("IsOpening") is not bool flag) unknown++;
                    else if(flag) openings++;
                }
                catch(CsiError) { unknown++; }
            }
        var overlap=Overlaps.Find(chords);
        return new { units, count=rows.Count,totalLength,knownVolume,knownWeight,incomplete,rows,
            by_section=groups.GroupBy(g=>(g.material,g.section)).Select(g=>new {
                g.Key.material,g.Key.section,count=g.Count(),length=g.Sum(r=>r.length),
                known_volume=g.Sum(r=>r.volume),known_weight=g.Sum(r=>r.weight),
                missing_volume=g.Count(r=>r.volume==null),missing_weight=g.Count(r=>r.weight==null)
            }).ToArray(),
            duplicate_endpoint_count=rows.Count-seen.Count,
            overlap_count=overlap.Count,overlaps=overlap.Pairs,overlap_excess_length=overlap.ExcessLength,
            net_frame_length=overlap.NetLength,overlap_tolerance=overlap.Tolerance,excluded_areas=areas.Count,
            excluded_openings=inspectOpenings?(int?)openings:null,unknown_openings=inspectOpenings?(int?)unknown:null,
            source="PropFrame.GetSectProps and PropMaterial.GetWeightAndMass",
            exclusions="Straight gross frame chords only. Overlaps counted per object in gross totals and weights. net_frame_length merges collinear overlaps. No offset, opening, modifier or reinforcement adjustments. No area or solid objects.",
            provenance=c.BuildProvenance() };
    }
}
