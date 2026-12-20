using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

// Explicit exports can be compared without attaching a mutable CSI session.
internal static class RevisionTools
{
    static readonly string[] Groups = ["concentrated","distributed","self_weight","other","reactions"];

    internal static void Register(McpServer server)
    {
        foreach (string name in new[] { "compare_models", "compare_analysis_results" })
        {
            bool results = name == "compare_analysis_results";
            server.AddTool(new McpToolDef
            {
                Name = name, ReadOnly = true, Toolset = "audit",
                Description = "Compare supplied revision exports by unique keys, reporting ambiguous, added, removed and changed rows. Map renamed objects and cases explicitly.",
                InputSchema = SchemaBuilder.Object(new()
                {
                    ["before"] = Object(), ["after"] = Object(),
                    ["keys"] = ArrayOf("string","Identity fields, including object and any station, case, step and side"),
                    ["object_map"] = Object(), ["case_map"] = Object(),
                    ["absolute"] = Num("Absolute tolerance in one quantity's units",0),
                    ["relative"] = Num("Relative tolerance fraction",0)
                },["before","after","keys"]),
                Handler = a => Task.FromResult<object?>(Compare(a,results))
            });
        }
        server.AddTool(new McpToolDef
        {
            Name = "check_equilibrium", ReadOnly = true, Toolset = "results",
            Description = "Provisional force and moment balance of supplied static resultants or linear force densities. Local components require basis vectors in global axes. Supply expected_ids from a separate inventory to check coverage including self-weight and distributed loads. Otherwise returns residuals only. Does not certify a CSI model.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["case"] = Str("Single static case"), ["units"] = Str("Consistent CSI unit system"),
                ["case_type"] = Str("Case type",["linear_static"]),
                ["expected_ids"] = Object(Groups.ToDictionary(g => g,
                    g => ArrayOf("string", "Expected " + g + " IDs from the source inventory")), Groups),
                ["inventory"] = Object(), ["origin"] = ArrayOf("number","Global XYZ"),
                ["force_tolerance"] = Num("Force residual limit"), ["moment_tolerance"] = Num("Moment residual limit")
            },["case","case_type","units","inventory","origin","force_tolerance","moment_tolerance"]),
            Handler = a => Task.FromResult<object?>(Balance(a))
        });
    }

    static string Label(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var s) &&
        !string.IsNullOrWhiteSpace(s) ? s : throw new ArgumentException("Missing identity or units");
    static double Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var d) &&
        double.IsFinite(d) ? d : throw new ArgumentException("Expected finite number");
    internal static object Balance(JsonObject a)
    {
        string load = Label(a["case"]), units = Label(a["units"]);
        if (!CsiBridgeCom.Units.ContainsKey(units) || (string?)a["case_type"] != "linear_static")
            throw new ArgumentException("Only linear static cases in recognized CSI units are supported");
        double[] Vector(JsonNode? n) => n is JsonArray v && v.Count == 3 ? v.Select(Number).ToArray() :
            throw new ArgumentException("Expected three global components");
        static double Dot(double[] x,double[] y)=>x.Zip(y,(u,v)=>u*v).Sum();
        static double[] Cross(double[] x,double[] y)=>[x[1]*y[2]-x[2]*y[1],x[2]*y[0]-x[0]*y[2],x[0]*y[1]-x[1]*y[0]];
        var origin = Vector(a["origin"]);
        var ft = Number(a["force_tolerance"]);
        var mt = Number(a["moment_tolerance"]);
        if (ft < 0 || mt < 0) throw new ArgumentException("Negative tolerance");
        var force = new double[3];
        var moment = new double[3];
        int applied = 0;
        var ids = new HashSet<string>();
        static JsonObject ReadGroups(JsonNode? node, string name)
        {
            if (node is not JsonObject obj || obj.Count != Groups.Length || Groups.Any(g => obj[g] is not JsonArray))
                throw new ArgumentException($"Supply all five groups in {name}, including explicit empty arrays");
            return obj;
        }
        var inventory = ReadGroups(a["inventory"], "inventory");
        var expected = new HashSet<(string group, string id)>();
        bool declared = a.ContainsKey("expected_ids");
        if (declared)
        {
            var manifest = ReadGroups(a["expected_ids"], "expected_ids");
            var unique = new HashSet<string>();
            foreach (var group in Groups)
            foreach (var node in manifest[group]!.AsArray())
            {
                string id = Label(node);
                if (!unique.Add(id)) throw new ArgumentException("Duplicate expected ID " + id);
                expected.Add((group,id));
            }
        }
        var unexpected = new List<object>();
        var contributions = new List<object>();
        foreach (var group in Groups)
        {
            var entries = inventory[group]!.AsArray();
            if (group == "reactions" && entries.Count == 0) throw new ArgumentException("No reactions");
            foreach (var item in entries)
            {
                if (item == null || !ids.Add(Label(item["id"])) || Label(item["case"]) != load ||
                    Label(item["units"]) != units)
                    throw new ArgumentException("Duplicate, wrong case or inconsistent units");
                string id = Label(item["id"]);
                if (declared && !expected.Remove((group,id))) unexpected.Add(new { group, id });
                var axes=Label(item["axes"]);
                double[][]? basis=null;
                if (axes=="local")
                {
                    basis=item["basis"]?.AsArray().Select(Vector).ToArray();
                    if (basis?.Length!=3 || basis.Any(x=>Math.Abs(Dot(x,x)-1)>1e-9) ||
                        Math.Abs(Dot(basis[0],basis[1]))>1e-9 ||
                        Cross(basis[0],basis[1]).Zip(basis[2]).Any(v=>Math.Abs(v.First-v.Second)>1e-9))
                        throw new ArgumentException("Expected right-handed orthonormal local axes in global coordinates");
                }
                else if (axes!="global" || item["basis"]!=null) throw new ArgumentException("Invalid axis definition");
                double[] Global(string field)
                {
                    var v=Vector(item[field]);
                    if (basis==null) return v;
                    return Enumerable.Range(0,3).Select(i=>v[0]*basis[0][i]+v[1]*basis[1][i]+v[2]*basis[2][i]).ToArray();
                }
                double[] f,m;
                var r=Vector(item["at"]).Zip(origin,(x,y)=>x-y).ToArray();
                if (item["end"]!=null || item["q_start"]!=null || item["q_end"]!=null)
                {
                    if (group is not ("distributed" or "self_weight") || item["force"]!=null || item["moment"]!=null)
                        throw new ArgumentException("Supply either a force density or a resultant");
                    var d=Vector(item["end"]).Zip(Vector(item["at"]),(x,y)=>x-y).ToArray();
                    double length=Math.Sqrt(Dot(d,d));
                    if (!(length>0)) throw new ArgumentException("Zero loaded length");
                    var q0=Global("q_start");
                    var q1=Global("q_end");
                    f=q0.Zip(q1,(x,y)=>length*(x+y)/2).ToArray();
                    // Integral of (s*d) cross q(s), for 0 <= s <= 1, about the start.
                    m=Cross(d,q0.Zip(q1,(x,y)=>length*(x+2*y)/6).ToArray());
                }
                else { f=Global("force"); m=Global("moment"); }
                var shift=Cross(r,f);
                var aboutOrigin=m.Zip(shift,(x,y)=>x+y).ToArray();
                contributions.Add(new { group, id, force=f, moment=aboutOrigin });
                for (int i=0;i<3;i++)
                {
                    force[i]+=f[i];
                    moment[i]+=aboutOrigin[i];
                }
                if (group != "reactions") applied++;
            }
        }
        if (applied == 0 || !force.Concat(moment).All(double.IsFinite)) throw new ArgumentException("Incomplete or overflowing inventory");
        var missing = expected.Select(x => new { x.group, x.id }).ToArray();
        bool mismatch = missing.Length != 0 || unexpected.Count != 0;
        bool within = force.All(x=>Math.Abs(x)<=ft) && moment.All(x=>Math.Abs(x)<=mt);
        return new
        {
            status = "provisional",
            inventory_status = !declared ? "unchecked" : mismatch ? "mismatch" : "matches_expected_ids",
            assessment = !declared ? "residuals_only" : mismatch ? "incomplete" : within ? "balanced" : "unbalanced",
            supplied_resultants_balance = !mismatch && within,
            units, origin, force, moment, count = ids.Count, contributions, missing, unexpected,
            scope = "Global residuals about the supplied origin. ID coverage checks only the supplied manifest. CSI model completeness is unverified."
        };
    }

    internal static object Compare(JsonObject a, bool results)
    {
        var keys = a["keys"]!.AsArray().Select(Label).ToArray();
        if (!keys.Contains("object") || results && !keys.Contains("case") || keys.Distinct().Count()!=keys.Length)
            throw new ArgumentException("Specify unique identity keys including object and case for results");
        var before = a["before"]!; var after = a["after"]!;
        if (Label(before["units"]) != Label(after["units"]) || Label(before["axes"]) != Label(after["axes"]))
            throw new ArgumentException("Normalize units and axes before comparison");
        var abs = a["absolute"] == null ? 0 : Number(a["absolute"]);
        var rel = a["relative"] == null ? 0 : Number(a["relative"]);
        if (abs < 0 || rel < 0) throw new ArgumentException("Negative tolerance");
        Dictionary<string,JsonObject[]> Index(JsonNode revision, bool map)
        {
            if (revision["rows"] is not JsonArray rows || rows.Count == 0) throw new ArgumentException("Missing revision rows");
            return rows.Select(x=>x!.AsObject()).GroupBy(row=>new JsonArray(keys.Select(key=>
            {
                var v=row[key] ?? throw new ArgumentException("Missing key " + key);
                if (map && key is "object" or "case" && a[key+"_map"]?[Label(v)] is JsonNode alias)
                    return JsonValue.Create(Label(alias));
                return v.DeepClone();
            }).ToArray()).ToJsonString()).ToDictionary(g=>g.Key,g=>g.ToArray());
        }
        var left=Index(before,true);
        var right=Index(after,false);
        var changes=new List<object>();
        foreach (var id in left.Keys.Union(right.Keys))
        {
            var old=left.GetValueOrDefault(id) ?? [];
            var current=right.GetValueOrDefault(id) ?? [];
            if (old.Length!=1 || current.Length!=1)
            {
                changes.Add(new { id, kind = old.Length>1 || current.Length>1 ? "ambiguous" : old.Length==0 ? "added" : "removed", before=old, after=current });
                continue;
            }
            foreach (var field in old[0].Select(x=>x.Key).Union(current[0].Select(x=>x.Key)).Except(keys))
            {
                var x=old[0][field];
                var y=current[0][field];
                if (x == null || y == null) { changes.Add(new { id, field, kind="missing", before=x, after=y }); continue; }
                if (JsonNode.DeepEquals(x,y)) continue;
                double? delta=null;
                if (x.GetValueKind()==System.Text.Json.JsonValueKind.Number && y.GetValueKind()==x.GetValueKind())
                {
                    delta=Number(y)-Number(x);
                    double limit=abs+rel*Math.Abs(Number(x));
                    if (!double.IsFinite(delta.Value) || !double.IsFinite(limit)) throw new ArgumentException("Numeric overflow");
                    if (Math.Abs(delta.Value)<=limit) continue;
                }
                changes.Add(new { id, field, kind="changed", before=x, after=y, delta });
            }
        }
        return new { status="provisional", before_revision=Label(before["revision"]), after_revision=Label(after["revision"]),
            units=Label(before["units"]), keys, changes };
    }
}
