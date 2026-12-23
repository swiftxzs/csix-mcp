using System.Globalization;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

// Explicit exports can be compared without attaching a mutable CSI session.
internal static class RevisionTools
{
    static readonly string[] Groups = ["concentrated","distributed","self_weight","other","reactions"];

    internal static void Register(McpServer server, CsiBridgeCom? com = null)
    {
        foreach (string name in new[] { "compare_models", "compare_analysis_results" })
        {
            bool results = name == "compare_analysis_results";
            server.AddTool(new McpToolDef
            {
                Name = name, ReadOnly = true, Toolset = "audit",
                Description = "Compare supplied revision exports by unique keys, OR compare two saved review_model JSON files via before_review_path and after_review_path. Map renamed objects and cases explicitly.",
                InputSchema = SchemaBuilder.Object(new()
                {
                    ["before"] = Object(), ["after"] = Object(),
                    ["keys"] = ArrayOf("string","Identity fields, including object and any station, case, step and side"),
                    ["before_review_path"] = Str("Path to earlier review.json produced by review_model"),
                    ["after_review_path"] = Str("Path to later review.json produced by review_model"),
                    ["object_map"] = Object(), ["case_map"] = Object(),
                    ["absolute"] = Num("Absolute tolerance in one quantity's units",0),
                    ["relative"] = Num("Relative tolerance fraction",0)
                }),
                Handler = a => Task.FromResult<object?>(Compare(a,results))
            });
        }
        server.AddTool(new McpToolDef
        {
            Name = "check_equilibrium", ReadOnly = true, Toolset = "results",
            Description = "Provisional force and moment balance of supplied static resultants or linear force densities, OR live global force check from the connected CSI model when from_model=true. Supply expected_ids from a separate inventory for manual coverage. Does not certify a CSI model.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["case"] = Str("Single static case"), ["units"] = Str("Consistent CSI unit system (optional when from_model=true)"),
                ["case_type"] = Str("Case type",["linear_static"]),
                ["from_model"] = Bool("Extract base reactions and available load assignments from the connected CSI model instead of manual inventory", false),
                ["expected_ids"] = Object(Groups.ToDictionary(g => g,
                    g => ArrayOf("string", "Expected " + g + " IDs from the source inventory")), Groups),
                ["inventory"] = Object(), ["origin"] = ArrayOf("number","Global XYZ"),
                ["force_tolerance"] = Num("Force residual limit", 1e-3), ["moment_tolerance"] = Num("Moment residual limit", 1e-3)
            },["case"]),
            Handler = a => (bool?)a["from_model"] == true
                ? (com is null ? throw new CsiError("No CSI connection available", CsiErrorCode.CONNECTION_LOST)
                    : com.Sta.RunAsync<object?>(() => BalanceFromModel(com, a)))
                : Task.FromResult<object?>(Balance(a))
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

    internal static object BalanceFromModel(CsiBridgeCom com, JsonObject a)
    {
        string loadCase = Label(a["case"]);
        double ft = a["force_tolerance"] == null ? 1e-3 : Number(a["force_tolerance"]);
        if (ft < 0) throw new ArgumentException("Negative tolerance");
        if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
        var status = Verification.Cases(com.Checked("Analyze.GetCaseStatus").Outputs);
        if (!status.TryGetValue(loadCase, out int caseStatus)) throw new ArgumentException("Unknown case " + loadCase);
        if (caseStatus != 4 || !com.IsModelLocked())
            throw new CsiError($"Case '{loadCase}' must be finished and the model locked.", CsiErrorCode.VERIFICATION_FAILED);

        string units = com.GetPresentUnitsName() ?? throw new InvalidDataException("Unknown present units");
        var loadInfo = com.Checked("LoadCases.StaticLinear.GetLoads", new object?[] { loadCase }).Outputs;
        var loadTypes = (loadInfo.GetValueOrDefault("LoadType") as List<object?>)?.Select(x => x?.ToString() ?? "").ToArray() ?? [];
        var loadNames = (loadInfo.GetValueOrDefault("LoadName") as List<object?>)?.Select(x => x?.ToString() ?? "").ToArray() ?? [];
        var scaleFactors = (loadInfo.GetValueOrDefault("SF") as List<object?>)?.Select(x => Convert.ToDouble(x)).ToArray() ?? [];
        if (loadNames.Length == 0)
            throw new CsiError($"Case '{loadCase}' has no linear static load assignments.", CsiErrorCode.API_UNSUPPORTED);

        using var selection = OutputSelection.Use(com, [loadCase], []);
        var reactRows = CsiBridgeCom.RowsFromColumns(com.Checked("Results.BaseReact").Outputs, "NumberResults")
            .Where(r => string.Equals(r.GetValueOrDefault("LoadCase")?.ToString(), loadCase, StringComparison.OrdinalIgnoreCase)).ToList();
        if (reactRows.Count == 0) throw new CsiError($"No base reaction rows for '{loadCase}'", CsiErrorCode.VERIFICATION_FAILED);
        if (reactRows.Count > 1) throw new CsiError($"Expected a single linear static base reaction row for '{loadCase}', got {reactRows.Count}", CsiErrorCode.API_UNSUPPORTED);
        double[] reaction = [
            Convert.ToDouble(reactRows[0]["FX"]),
            Convert.ToDouble(reactRows[0]["FY"]),
            Convert.ToDouble(reactRows[0]["FZ"])
        ];

        var unverified = new List<string>();
        var supported = new List<string>();
        var patternFactors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < loadNames.Length; i++)
        {
            if (!string.Equals(loadTypes[i], "Load", StringComparison.OrdinalIgnoreCase))
            {
                unverified.Add($"Unsupported load type '{loadTypes[i]}' ({loadNames[i]})");
                continue;
            }
            patternFactors[loadNames[i]] = patternFactors.GetValueOrDefault(loadNames[i]) + scaleFactors[i];
        }

        double[] applied = [0, 0, 0];
        bool hasSelfWeight = false;
        double selfWtScale = 0;
        foreach (var (pat, sf) in patternFactors)
        {
            try
            {
                var sw = com.Invoke("LoadPatterns.GetSelfWTMultiplier", new Dictionary<string, object?> { ["Name"] = pat }).Outputs;
                double mult = Convert.ToDouble(sw.GetValueOrDefault("SelfWTMultiplier") ?? 0);
                if (Math.Abs(mult) > 0) { hasSelfWeight = true; selfWtScale += sf * mult; }
            }
            catch { unverified.Add($"Could not read self-weight multiplier for pattern '{pat}'"); }
        }

        // Joint concentrated forces (global)
        var points = Engineering.Names(com, "PointObj.GetNameList");
        int jointLoadsCount = 0;
        foreach (var pt in points)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            try
            {
                var outp = com.Checked("PointObj.GetLoadForce", new object?[] { pt }).Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(outp, "NumberItems");
                foreach (var r in rows)
                {
                    var pat = r.GetValueOrDefault("LoadPat")?.ToString() ?? "";
                    if (!patternFactors.TryGetValue(pat, out double sf)) continue;
                    var csys = r.GetValueOrDefault("CSys")?.ToString() ?? "Global";
                    if (!string.Equals(csys, "Global", StringComparison.OrdinalIgnoreCase))
                    {
                        unverified.Add($"Non-global joint load on {pt} ({csys})");
                        continue;
                    }
                    applied[0] += sf * Convert.ToDouble(r.GetValueOrDefault("F1") ?? 0);
                    applied[1] += sf * Convert.ToDouble(r.GetValueOrDefault("F2") ?? 0);
                    applied[2] += sf * Convert.ToDouble(r.GetValueOrDefault("F3") ?? 0);
                    jointLoadsCount++;
                }
            }
            catch { unverified.Add($"Joint load query failed on {pt}"); break; }
        }
        if (jointLoadsCount > 0) supported.Add($"joint_forces ({jointLoadsCount})");

        // Cache joint coordinates for frame/area load integration and self-weight
        var ptPos = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        double[] GetPos(string pt)
        {
            if (ptPos.TryGetValue(pt, out var p)) return p;
            var o = com.Checked("PointObj.GetCoordCartesian", new object?[] { pt }).Outputs;
            return ptPos[pt] = [StructuralTools.Coordinate(o["X"]), StructuralTools.Coordinate(o["Y"]), StructuralTools.Coordinate(o["Z"])];
        }

        // Frame distributed and point loads
        var frames = Engineering.Names(com, "FrameObj.GetNameList");
        int frameDistCount = 0, framePointCount = 0;
        foreach (var fr in frames)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            double[]? p1 = null, p2 = null;
            double len = 0, dx = 0, dy = 0, dz = 0;
            void EnsureGeom()
            {
                if (p1 != null) return;
                var pts = com.Checked("FrameObj.GetPoints", new object?[] { fr }).Outputs;
                p1 = GetPos((string)pts["Point1"]!);
                p2 = GetPos((string)pts["Point2"]!);
                dx = p2[0] - p1[0]; dy = p2[1] - p1[1]; dz = p2[2] - p1[2];
                len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            try
            {
                var dOut = com.Checked("FrameObj.GetLoadDistributed", new object?[] { fr }).Outputs;
                foreach (var r in CsiBridgeCom.RowsFromColumns(dOut, "NumberItems"))
                {
                    var pat = r.GetValueOrDefault("LoadPat")?.ToString() ?? "";
                    if (!patternFactors.TryGetValue(pat, out double sf)) continue;
                    int myType = Convert.ToInt32(r.GetValueOrDefault("MyType") ?? 1);
                    if (myType != 1) continue; // Moments do not contribute to global FX/FY/FZ resultant
                    var csys = r.GetValueOrDefault("CSys")?.ToString() ?? "Global";
                    int dir = Convert.ToInt32(r.GetValueOrDefault("Dir") ?? 0);
                    if (!string.Equals(csys, "Global", StringComparison.OrdinalIgnoreCase))
                    {
                        unverified.Add($"Non-global distributed load on frame {fr} ({csys})");
                        continue;
                    }
                    EnsureGeom();
                    double rd1 = Convert.ToDouble(r.GetValueOrDefault("RD1") ?? 0);
                    double rd2 = Convert.ToDouble(r.GetValueOrDefault("RD2") ?? 1);
                    double val1 = Convert.ToDouble(r.GetValueOrDefault("Val1") ?? 0);
                    double val2 = Convert.ToDouble(r.GetValueOrDefault("Val2") ?? 0);
                    double frac = Math.Abs(rd2 - rd1);
                    double qAvg = 0.5 * (val1 + val2);
                    if (!AddDirectedForce(applied, dir, sf * qAvg, len * frac,
                        Math.Sqrt(dy * dy + dz * dz) * frac,
                        Math.Sqrt(dx * dx + dz * dz) * frac,
                        Math.Sqrt(dx * dx + dy * dy) * frac))
                        unverified.Add($"Unsupported distributed load direction {dir} on frame {fr}");
                    else frameDistCount++;
                }
            }
            catch { unverified.Add($"Frame distributed load query failed on {fr}"); break; }
            try
            {
                var pOut = com.Checked("FrameObj.GetLoadPoint", new object?[] { fr }).Outputs;
                foreach (var r in CsiBridgeCom.RowsFromColumns(pOut, "NumberItems"))
                {
                    var pat = r.GetValueOrDefault("LoadPat")?.ToString() ?? "";
                    if (!patternFactors.TryGetValue(pat, out double sf)) continue;
                    int myType = Convert.ToInt32(r.GetValueOrDefault("MyType") ?? 1);
                    if (myType != 1) continue;
                    var csys = r.GetValueOrDefault("CSys")?.ToString() ?? "Global";
                    int dir = Convert.ToInt32(r.GetValueOrDefault("Dir") ?? 0);
                    if (!string.Equals(csys, "Global", StringComparison.OrdinalIgnoreCase))
                    {
                        unverified.Add($"Non-global point load on frame {fr} ({csys})");
                        continue;
                    }
                    double val = Convert.ToDouble(r.GetValueOrDefault("Val") ?? 0);
                    if (!AddDirectedForce(applied, dir, sf * val, 1, 1, 1, 1))
                        unverified.Add($"Unsupported point load direction {dir} on frame {fr}");
                    else framePointCount++;
                }
            }
            catch { unverified.Add($"Frame point load query failed on {fr}"); break; }
        }
        if (frameDistCount > 0) supported.Add($"frame_distributed_loads ({frameDistCount})");
        if (framePointCount > 0) supported.Add($"frame_point_loads ({framePointCount})");

        // Area uniform loads and area self-weight
        var areas = Engineering.Names(com, "AreaObj.GetNameList");
        int areaUniformCount = 0, areaSelfWtCount = 0;
        var areaPropCache = new Dictionary<string, (double Thickness, double UnitWeight)?>(StringComparer.OrdinalIgnoreCase);
        foreach (var ar in areas)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            bool isOpening = false;
            try { isOpening = com.Checked("AreaObj.GetOpening", new object?[] { ar }).Outputs.GetValueOrDefault("IsOpening") is true; }
            catch { }
            if (isOpening) continue;

            double[]? areaVec = null;
            double areaMag = 0;
            void EnsureAreaGeom()
            {
                if (areaVec != null) return;
                var ptsOut = com.Checked("AreaObj.GetPoints", new object?[] { ar }).Outputs;
                var ptNames = (ptsOut["Point"] as List<object?>)?.Select(x => x!.ToString()!).ToArray() ?? [];
                var coords = ptNames.Select(GetPos).ToArray();
                (areaVec, areaMag) = PolygonAreaVector(coords);
            }

            try
            {
                var uOut = com.Checked("AreaObj.GetLoadUniform", new object?[] { ar }).Outputs;
                foreach (var r in CsiBridgeCom.RowsFromColumns(uOut, "NumberItems"))
                {
                    var pat = r.GetValueOrDefault("LoadPat")?.ToString() ?? "";
                    if (!patternFactors.TryGetValue(pat, out double sf)) continue;
                    var csys = r.GetValueOrDefault("CSys")?.ToString() ?? "Global";
                    int dir = Convert.ToInt32(r.GetValueOrDefault("Dir") ?? 0);
                    if (!string.Equals(csys, "Global", StringComparison.OrdinalIgnoreCase))
                    {
                        unverified.Add($"Non-global uniform load on area {ar} ({csys})");
                        continue;
                    }
                    EnsureAreaGeom();
                    double val = Convert.ToDouble(r.GetValueOrDefault("Value") ?? 0);
                    if (!AddDirectedForce(applied, dir, sf * val, areaMag,
                        Math.Abs(areaVec![0]), Math.Abs(areaVec[1]), Math.Abs(areaVec[2])))
                        unverified.Add($"Unsupported uniform load direction {dir} on area {ar}");
                    else areaUniformCount++;
                }
            }
            catch { unverified.Add($"Area uniform load query failed on {ar}"); break; }

            if (hasSelfWeight)
            {
                try
                {
                    var propName = com.Checked("AreaObj.GetProperty", new object?[] { ar }).Outputs["PropName"]?.ToString() ?? "";
                    if (!areaPropCache.TryGetValue(propName, out var propInfo))
                    {
                        propInfo = ReadAreaSelfWeightProps(com, propName);
                        areaPropCache[propName] = propInfo;
                    }
                    if (propInfo is not var (thk, w))
                        unverified.Add($"Unavailable thickness or unit weight for area property '{propName}'");
                    else
                    {
                        EnsureAreaGeom();
                        applied[2] -= selfWtScale * areaMag * thk * w;
                        areaSelfWtCount++;
                    }
                }
                catch (Exception ex) { unverified.Add($"Area self-weight unavailable on {ar}: {ex.Message}"); }
            }
        }
        if (areaUniformCount > 0) supported.Add($"area_uniform_loads ({areaUniformCount})");
        if (areaSelfWtCount > 0) supported.Add($"area_self_weight ({areaSelfWtCount} areas, scale {selfWtScale:G6})");

        // Frame self-weight
        if (hasSelfWeight && frames.Count > 0)
        {
            try
            {
                var takeoffJson = System.Text.Json.JsonSerializer.SerializeToNode(
                    StructuralTools.TakeoffForEquilibrium(com, units))!.AsObject();
                int missing = (int?)takeoffJson["incomplete"] ?? 0;
                double weight = (double?)takeoffJson["knownWeight"] ?? 0;
                if (missing > 0) unverified.Add($"{missing} frames missing material weight density");
                if ((int?)takeoffJson["overlap_count"] is > 0 and var ov) unverified.Add($"{ov} overlapping frame pairs may double-count gross weight");
                applied[2] -= selfWtScale * weight;
                supported.Add($"frame_self_weight ({frames.Count} frames, scale {selfWtScale:G6})");
            }
            catch (Exception ex) { unverified.Add($"Self-weight estimate unavailable: {ex.Message}"); }
        }

        // Flag remaining unsupported load tables if present for active patterns.
        foreach (var table in new[] { "Area Loads - Surface Pressure", "Area Loads - Uniform To Frame", "Tendon Loads - Gravity", "Frame Loads - Temperature", "Area Loads - Temperature" })
        {
            try
            {
                var rows = BridgeDemands.Table(com, table);
                int hit = rows.Count(r => patternFactors.ContainsKey(r.GetValueOrDefault("LoadPat")?.ToString()?.Trim() ?? ""));
                if (hit > 0) unverified.Add($"{table} ({hit} rows not summed in live check)");
            }
            catch { }
        }

        double[] residual = [applied[0] + reaction[0], applied[1] + reaction[1], applied[2] + reaction[2]];
        bool complete = unverified.Count == 0 && supported.Count > 0;
        bool within = residual.All(v => Math.Abs(v) <= ft);
        return new
        {
            status = "provisional",
            mode = "live_model",
            @case = loadCase,
            units,
            inventory_status = complete ? "supported_sources_complete" : "partial_model_extract",
            assessment = !complete ? "residuals_only" : within ? "balanced" : "unbalanced",
            applied_force = applied,
            base_reaction = reaction,
            force_residual = residual,
            force_tolerance = ft,
            supported_sources = supported,
            unverified_sources = unverified,
            provenance = com.BuildProvenance(),
            scope = "Global FX/FY/FZ balance from CSI BaseReact and supported linear static sources (joint forces, frame distributed/point loads, area uniform loads, frame/area self-weight). Unverified load types force residuals_only."
        };
    }

    internal static bool AddDirectedForce(double[] applied, int dir, double intensity, double fullMeasure, double projX, double projY, double projZ)
    {
        switch (dir)
        {
            case 4: applied[0] += intensity * fullMeasure; return true;  // Global X
            case 5: applied[1] += intensity * fullMeasure; return true;  // Global Y
            case 6: applied[2] += intensity * fullMeasure; return true;  // Global Z
            case 7: applied[0] += intensity * projX; return true;        // Projected Global X (YZ projection)
            case 8: applied[1] += intensity * projY; return true;        // Projected Global Y (XZ projection)
            case 9: applied[2] += intensity * projZ; return true;        // Projected Global Z (XY projection)
            case 10: applied[2] -= intensity * fullMeasure; return true; // Gravity (-Z)
            case 11: applied[2] -= intensity * projZ; return true;       // Projected Gravity (-Z on XY projection)
            default: return false;
        }
    }

    internal static (double[] Vector, double Area) PolygonAreaVector(double[][] pts)
    {
        double vx = 0, vy = 0, vz = 0;
        if (pts.Length >= 3)
        {
            var p0 = pts[0];
            for (int i = 1; i < pts.Length - 1; i++)
            {
                double ax = pts[i][0] - p0[0], ay = pts[i][1] - p0[1], az = pts[i][2] - p0[2];
                double bx = pts[i + 1][0] - p0[0], by = pts[i + 1][1] - p0[1], bz = pts[i + 1][2] - p0[2];
                vx += 0.5 * (ay * bz - az * by);
                vy += 0.5 * (az * bx - ax * bz);
                vz += 0.5 * (ax * by - ay * bx);
            }
        }
        return ([vx, vy, vz], Math.Sqrt(vx * vx + vy * vy + vz * vz));
    }

    static (double Thickness, double UnitWeight)? ReadAreaSelfWeightProps(CsiBridgeCom com, string propName)
    {
        if (string.IsNullOrWhiteSpace(propName)) return null;
        string? mat = null;
        double thk = 0;
        foreach (var method in new[] { "PropArea.GetShell_1", "PropArea.GetSlab", "PropArea.GetWall" })
        {
            try
            {
                var o = com.Checked(method, new object?[] { propName }).Outputs;
                mat = o.GetValueOrDefault("MatProp")?.ToString();
                if (o.GetValueOrDefault("Thickness") is object t) thk = Convert.ToDouble(t);
                if (!string.IsNullOrWhiteSpace(mat) && thk > 0) break;
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(mat) || thk <= 0) return null;
        var wObj = com.Checked("PropMaterial.GetWeightAndMass", new object?[] { mat }).Outputs.GetValueOrDefault("W");
        double w = StructuralTools.Coordinate(wObj);
        return w > 0 ? (thk, w) : null;
    }

    internal static object Compare(JsonObject a, bool results)
    {
        if (a["before_review_path"] != null || a["after_review_path"] != null)
        {
            var absTol = a["absolute"] == null ? 0 : Number(a["absolute"]);
            var relTol = a["relative"] == null ? 0 : Number(a["relative"]);
            if (absTol < 0 || relTol < 0) throw new ArgumentException("Negative tolerance");
            return CompareReviews(Label(a["before_review_path"]), Label(a["after_review_path"]), absTol, relTol);
        }
        if (a["keys"] is not JsonArray || a["before"] is null || a["after"] is null)
            throw new ArgumentException("Supply either before/after/keys or before_review_path/after_review_path");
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

    internal static object CompareReviews(string beforePath, string afterPath, double absTol, double relTol)
    {
        if (!File.Exists(beforePath)) throw new ArgumentException("Missing before review file");
        if (!File.Exists(afterPath)) throw new ArgumentException("Missing after review file");
        var left = JsonNode.Parse(File.ReadAllText(beforePath))?.AsObject() ?? throw new ArgumentException("Invalid before review JSON");
        var right = JsonNode.Parse(File.ReadAllText(afterPath))?.AsObject() ?? throw new ArgumentException("Invalid after review JSON");
        if ((int?)left["schema_version"] != 1 || (int?)right["schema_version"] != 1)
            throw new ArgumentException("Expected review_model JSON with schema_version 1");
        string prodL = Label(left["product"]), prodR = Label(right["product"]);
        if (!string.Equals(prodL, prodR, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Product mismatch: {prodL} vs {prodR}");
        string? unitsL = left["identity"]?["present_units"]?.GetValue<string>();
        string? unitsR = right["identity"]?["present_units"]?.GetValue<string>();
        if (!string.Equals(unitsL, unitsR, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Units mismatch: {unitsL} vs {unitsR}");

        static Dictionary<string, JsonObject> StepsByKey(JsonObject doc)
        {
            var map = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in doc["steps"]?.AsArray() ?? [])
                if (s is JsonObject o)
                {
                    var key = $"{(string?)o["Tool"]}|{(string?)o["Subject"]}";
                    map[key] = o;
                }
            return map;
        }
        var ls = StepsByKey(left);
        var rs = StepsByKey(right);
        var stepChanges = new List<object>();
        foreach (var key in ls.Keys.Union(rs.Keys, StringComparer.OrdinalIgnoreCase).Order())
        {
            string? ol = ls.TryGetValue(key, out var a) ? (string?)a["Outcome"] : null;
            string? or_ = rs.TryGetValue(key, out var b) ? (string?)b["Outcome"] : null;
            if (ol != or_) stepChanges.Add(new { step = key, before = ol, after = or_ });
        }

        var numericDeltas = new List<object>();
        void DiffNum(string category, string metric, JsonNode? x, JsonNode? y)
        {
            if (x is not JsonValue xv || y is not JsonValue yv) return;
            if (!xv.TryGetValue<double>(out var a) || !yv.TryGetValue<double>(out var b)) return;
            if (!double.IsFinite(a) || !double.IsFinite(b)) return;
            double delta = b - a;
            double limit = absTol + relTol * Math.Abs(a);
            if (Math.Abs(delta) <= limit) return;
            double? pct = Math.Abs(a) > 1e-12 ? Math.Round(delta / Math.Abs(a) * 100.0, 4) : null;
            numericDeltas.Add(new { category, metric, before = a, after = b, delta, percent_change = pct });
        }

        var profL = ls.GetValueOrDefault("get_model_profile|")?["Data"];
        var profR = rs.GetValueOrDefault("get_model_profile|")?["Data"];
        foreach (var field in new[] { "points", "frames", "areas", "load_cases" })
            DiffNum("model_profile", field, profL?[field], profR?[field]);

        var takeL = ls.GetValueOrDefault("material_takeoff|")?["Data"];
        var takeR = rs.GetValueOrDefault("material_takeoff|")?["Data"];
        foreach (var field in new[] { "totalLength", "net_frame_length", "knownWeight", "overlap_count", "incomplete" })
            DiffNum("material_takeoff", field, takeL?[field], takeR?[field]);

        static Dictionary<string, JsonObject> Reactions(JsonNode? verifyData)
        {
            var dict = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            var list = (verifyData?["rows"] ?? verifyData?["base_reactions"])?.AsArray() ?? [];
            foreach (var r in list)
                if (r is JsonObject o && o["LoadCase"]?.ToString() is string lc)
                    dict[$"{lc}|{o["StepType"]}|{o["StepNum"]}"] = o;
            return dict;
        }
        var brL = Reactions(ls.GetValueOrDefault("verify_analysis|")?["Data"]);
        var brR = Reactions(rs.GetValueOrDefault("verify_analysis|")?["Data"]);
        foreach (var key in brL.Keys.Intersect(brR.Keys, StringComparer.OrdinalIgnoreCase).Order())
            foreach (var comp in new[] { "FX", "FY", "FZ", "MX", "MY", "MZ" })
                DiffNum("base_reactions", $"{key}.{comp}", brL[key][comp], brR[key][comp]);

        return new
        {
            status = "provisional",
            mode = "review_comparison",
            product = prodL,
            units = unitsL,
            before_file = left["identity"]?["model_file"]?.ToString(),
            after_file = right["identity"]?["model_file"]?.ToString(),
            step_outcome_changes = stepChanges,
            numeric_changes = numericDeltas,
            change_count = stepChanges.Count + numericDeltas.Count
        };
    }
}
