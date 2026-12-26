using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

internal static partial class StructuralTools
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    internal static void Register(McpServer server, CsiBridgeCom com)
    {
        void Add(string name, string description, Func<JsonObject, object> read, JsonObject? schema = null)
        {
            server.AddTool(new McpToolDef
            {
                Name = name,
                Description = description,
                ReadOnly = true,
                Idempotent = true,
                Toolset = "inspection",
                InputSchema = schema ?? SchemaBuilder.Object(),
                Handler = args => com.Sta.RunAsync<object?>(() => read(args))
            });
        }
        server.AddTool(new McpToolDef
        {
            Name = "configuration_doctor",
            Description = "Offline checks of Codex, Claude Code and Antigravity registrations and deadlines, gateway versions, active processes and CSI plugin visibility. No changes.",
            ReadOnly = true,
            Toolset = "meta",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => Task.FromResult<object?>(ConfigurationDoctor.Inspect(server.Options.ToolTimeoutSeconds))
        });
        Spatial(server,com);
        Add("query_objects", "Page through joints, frames or areas. Filter by names, section, material, group, story or global joint bounds in current units.",
            a => Query(com, a, false), SchemaBuilder.Object(new()
            {
                ["kind"] = Str("Object type", ["point", "frame", "area"], "frame"),
                ["names"] = ArrayOf("string", "Object names"),
                ["section"] = Str("Frame section"),
                ["material"] = Str("Frame section material"),
                ["story"] = Str("ETABS story"),
                ["group"] = Str("CSI group"),
                ["bounds"] = ArrayOf("number", "xmin,ymin,zmin,xmax,ymax,zmax. Any defining joint inside."),
                ["cursor"] = Int("Offset in source objects", 0),
                ["limit"] = Int("Source objects to scan, 1..1000", 100)
            }));
        Add("get_object_properties", "Read one joint, frame or area, including defining joints and selected assignments.",
            a => Query(com, a, true), SchemaBuilder.Object(new()
            {
                ["kind"] = Str("Object type", ["point", "frame", "area"]),
                ["name"] = Str("Object name")
            }, ["kind", "name"]));
        foreach (var (name, description) in new (string, string)[]
        {
            ("audit_structural_model","Screen joint, frame and area topology, restraints, selected loads and response combinations."),
            ("check_connectivity","Connected components and isolated joints in frame and area topology."),
            ("find_duplicate_objects","Coincident joint candidates, frames with identical endpoints and areas sharing the same joint set."),
            ("find_unconnected_objects","Joints unused by frames or areas, and disconnected components."),
            ("check_restraints","Screen local joint restraint flags by component. Does not prove stability."),
            ("check_load_assignments","Check joint forces, frame point and distributed load assignments against load patterns."),
            ("check_load_combinations","Check response combination factors, nested references, cycles and missing cases.")
        })
            Add(name, description, a => Audit(com, name, a), SchemaBuilder.Object(new()
            {
                ["tolerance"] = Num("Coincidence distance in current length units", 1e-6),
                ["limit"] = Int("Maximum examples per finding, 1..1000", 100)
            }));
        Add("get_solver_diagnostics", "Read analysis case statuses and available CSI analysis message tables. Missing diagnostics are reported explicitly.",
            _ => Diagnostics(com, false));
        Add("get_design_summary", "List available design results, status messages and governing ratios from recognized result columns. Does not run design.",
            _ => Diagnostics(com, true));
    }

    static Row Call(CsiBridgeCom com, string path, string name) => com.Checked(path, new object?[] { name }).Outputs;
    static List<string> Names(CsiBridgeCom com, string type) => Engineering.Names(com, type + ".GetNameList");
    static string[] Strings(Row row, string key) => ((List<object?>)row[key]!).Select(x => x!.ToString()!).ToArray();
    static double[] Position(CsiBridgeCom com, string name)
    {
        var p = Call(com, "PointObj.GetCoordCartesian", name);
        return new[] { "X", "Y", "Z" }.Select(k => Coordinate(p[k])).ToArray();
    }
    // JSON transport decodes integer-valued doubles (including zero) as int or long.
    internal static double Coordinate(object? value) => value is double or int or long && double.IsFinite(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture))
        ? Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture) : throw new InvalidDataException("Invalid joint coordinate");

    static string[] Points(CsiBridgeCom com, string kind, string name)
    {
        if (kind == "point") return [name];
        var row = Call(com, kind == "frame" ? "FrameObj.GetPoints" : "AreaObj.GetPoints", name);
        if (kind == "area") return Strings(row, "Point");
        return [(string)row["Point1"]!, (string)row["Point2"]!];
    }
    static int Limit(JsonObject args) => ((int?)args["limit"] ?? 100) is >= 1 and <= 1000 and var n
        ? n : throw new ArgumentException("limit must be 1..1000");

    static object Query(CsiBridgeCom com, JsonObject a, bool one, bool intersect = false)
    {
        var kind = (string?)a["kind"] ?? "frame";
        var type = kind switch { "point" => "PointObj", "frame" => "FrameObj", "area" => "AreaObj", _ => throw new ArgumentException("Unknown kind") };
        if (kind != "frame" && (a["material"] != null || a["section"] != null)) throw new ArgumentException("Section and material require frame");
        if (a["story"] != null && !com.ProductCfg.IsEtabs) throw new ArgumentException("Story requires ETABS");
        var bounds = a["bounds"]?.AsArray().Select(x => (double)x!).ToArray();
        if (bounds != null && (bounds.Length != 6 || !bounds.All(double.IsFinite) || Enumerable.Range(0, 3).Any(i => bounds[i] > bounds[i + 3])))
            throw new ArgumentException("Invalid bounds");
        var names = Names(com, type);
        if (one) names = names.Where(n => CI.Equals(n, (string?)a["name"])).ToList();
        else if (a["names"] is JsonArray filter)
        {
            var wanted = filter.Select(x => (string)x!).ToHashSet(CI);
            names = names.Where(wanted.Contains).ToList();
        }
        if (one && names.Count != 1) throw new ArgumentException("Object not found");
        int start = (int?)a["cursor"] ?? 0;
        if (start < 0 || start > names.Count) throw new ArgumentException("Invalid cursor");
        int end = start + Math.Min(Limit(a), names.Count - start);
        var rows = new List<Row>();
        for (int i = start; i < end; i++)
        {
            var name = names[i];
            var row = new Row { ["name"] = name, ["kind"] = kind };
            if (a["group"] != null || one)
            {
                var groups = Call(com, type + ".GetGroupAssign", name);
                var list = groups.Values.OfType<List<object?>>().FirstOrDefault() ?? [];
                if (a["group"] != null && !list.Any(x => CI.Equals(x?.ToString(), (string?)a["group"]))) continue;
                row["groups"] = list;
            }
            if (com.ProductCfg.IsEtabs && (one || a["story"] != null))
            {
                var story = Call(com, type + ".GetLabelFromName", name)["Story"];
                if (a["story"] != null && !CI.Equals(story?.ToString(), (string?)a["story"])) continue;
                row["story"] = story;
            }
            if (kind == "frame")
            {
                string section = (string)Call(com, "FrameObj.GetSection", name)["PropName"]!;
                if (a["section"] != null && !CI.Equals(section, (string?)a["section"])) continue;
                row["section"] = section;
                if (a["material"] != null || one)
                {
                    var prop = Call(com, "PropFrame.GetMaterial", section);
                    var material = prop.Values.OfType<string>().FirstOrDefault();
                    if (a["material"] != null && !CI.Equals(material, (string?)a["material"])) continue;
                    row["material"] = material;
                }
                if (one)
                {
                    row["point_loads"] = Call(com, "FrameObj.GetLoadPoint", name);
                    row["distributed_loads"] = Call(com, "FrameObj.GetLoadDistributed", name);
                    row["releases"] = Call(com, "FrameObj.GetReleases", name);
                }
            }
            if (one && kind == "point")
            {
                row["restraints"] = Call(com, "PointObj.GetRestraint", name)["Value"];
                row["forces"] = Call(com, "PointObj.GetLoadForce", name);
            }
            if (one && kind == "area") row["property"] = Call(com, "AreaObj.GetProperty", name);
            var joints = Points(com, kind, name);
            row["joints"] = joints;
            if (one || bounds != null || kind == "point")
            {
                var coords = joints.Select(j => Position(com, j)).ToArray();
                if (bounds != null && !(intersect && kind == "frame" && Intersects(coords[0], coords[1], bounds)) && !coords.Any(p => Enumerable.Range(0, 3).All(k => p[k] >= bounds[k] && p[k] <= bounds[k + 3]))) continue;
                row["coordinates"] = coords;
            }
            rows.Add(row);
        }
        return new { rows, scanned = end - start, next_cursor = end < names.Count ? (int?)end : null, provenance = com.BuildProvenance() };
    }

    internal static object Topology(Dictionary<string, double[]> nodes, Dictionary<string, string[]> members,
        Dictionary<string, bool[]> supports, double tolerance, int limit)
    {
        if (!double.IsFinite(tolerance) || tolerance <= 0) throw new ArgumentException("Specify positive tolerance");
        var parent = nodes.Keys.ToDictionary(n => n, n => n, CI);
        var used = new HashSet<string>(CI);
        string Root(string n)
        {
            while (parent[n] != n) { parent[n] = parent[parent[n]]; n = parent[n]; }
            return n;
        }
        var geometry = new Dictionary<string, string>(CI);
        var repeated = new List<string[]>();
        var degenerate = new List<string>();
        foreach (var (name, joints) in members)
        {
            if (joints.Length < 2 || joints.Any(j => !parent.ContainsKey(j))) throw new InvalidDataException($"Invalid joints on {name}");
            var key = name.Split(':')[0] + ":" + System.Text.Json.JsonSerializer.Serialize(joints.Order(CI));
            if (!geometry.TryAdd(key, name)) repeated.Add([geometry[key], name]);
            if (joints.Distinct(CI).Count() != joints.Length ||
                joints.Length == 2 && Distance(nodes[joints[0]], nodes[joints[1]]) <= tolerance) degenerate.Add(name);
            foreach (var j in joints) { used.Add(j); parent[Root(j)] = Root(joints[0]); }
        }
        var bins = new Dictionary<(long, long, long), List<string>>();
        var coincident = new List<string[]>();
        foreach (var (name, p) in nodes)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            long Bin(double value) => checked((long)Math.Floor(value / tolerance));
            long x = Bin(p[0]), y = Bin(p[1]), z = Bin(p[2]);
            string? match = null;
            for (int i = -1; i <= 1 && match == null; i++)
                for (int j = -1; j <= 1 && match == null; j++)
                    for (int k = -1; k <= 1 && match == null; k++)
                        if (bins.TryGetValue((x + i, y + j, z + k), out var bucket))
                            match = bucket.FirstOrDefault(n => Distance(nodes[n], p) <= tolerance);
            if (match != null) coincident.Add([match, name]);
            if (!bins.TryGetValue((x, y, z), out var bin)) bins[(x, y, z)] = bin = [];
            bin.Add(name);
        }
        var groups = nodes.Keys.GroupBy(Root, CI).ToArray();
        var components = groups.Select(g => new
        {
            first_joint = g.Key,
            count = g.Count(),
            restrained_joints = supports.Count == 0 ? (int?)null : g.Count(j => supports.TryGetValue(j, out var flags) && flags.Any(b => b))
        }).ToArray();
        var isolated = nodes.Keys.Where(n => !used.Contains(n)).ToArray();
        return new
        {
            component_count = groups.Length,
            components = components.Take(limit),
            isolated_count = isolated.Length,
            isolated = isolated.Take(limit),
            coincident_count = coincident.Count,
            coincident = coincident.Take(limit),
            duplicate_count = repeated.Count,
            duplicates = repeated.Take(limit),
            degenerate_count = degenerate.Count,
            degenerate = degenerate.Take(limit),
            restraint_checks = supports.Count,
            unsupported_components = components.Where(c => supports.Count > 0 && c.restrained_joints == 0).Take(limit),
            restraint_flags = supports.Where(kv => kv.Value.Any(flag => flag)).Take(limit).ToDictionary(),
            scope = "Frame and area incidence only. Links, springs, offsets, constraints and meshing can change connectivity. Restraints are local, not a stability test."
        };
    }

    static double Distance(double[] a, double[] b) => Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(a[i] - b[i], 2)));

    static object Audit(CsiBridgeCom com, string tool, JsonObject args)
    {
        bool all = tool == "audit_structural_model";
        int limit = Limit(args);
        if ((double?)args["tolerance"] is <= 0) throw new ArgumentException("Specify positive tolerance");
        var result = new Row { ["provenance"] = com.BuildProvenance() };
        McpServer.ReportProgress(1, 3, $"Auditing {com.Product} ({tool})...");
        if (all || tool == "check_load_combinations") result["combinations"] = Combinations(com, limit);
        if (tool == "check_load_combinations") return result;
        var points = Names(com, "PointObj");
        McpServer.ReportProgress(2, 3, $"Inspecting {points.Count} joints...");
        var frames = Names(com, "FrameObj");
        if (all || tool == "check_load_assignments") result["loads"] = Loads(com, points, frames, limit);
        if (tool == "check_load_assignments") return result;
        var members = new Dictionary<string, string[]>(CI);
        foreach (var f in frames) members["frame:" + f] = Points(com, "frame", f);
        foreach (var a in Names(com, "AreaObj")) members["area:" + a] = Points(com, "area", a);
        var supports = new Dictionary<string, bool[]>(CI);
        if (all || tool == "check_restraints")
            foreach (var n in points)
            {
                var flags = ((List<object?>)Call(com, "PointObj.GetRestraint", n)["Value"]!).Cast<bool>().ToArray();
                if (flags.Length != 6) throw new InvalidDataException("Invalid restraint count");
                supports[n] = flags;
            }
        result["topology"] = Topology(points.ToDictionary(n => n, n => Position(com, n), CI), members, supports, (double?)args["tolerance"] ?? 1e-6, limit);
        return result;
    }

    static object Loads(CsiBridgeCom com, List<string> points, List<string> frames, int limit)
    {
        var patterns = Names(com, "LoadPatterns").ToHashSet(CI);
        var counts = new Dictionary<string, int>(CI);
        foreach (var (path, objects) in new[] { ("PointObj.GetLoadForce", points), ("FrameObj.GetLoadPoint", frames), ("FrameObj.GetLoadDistributed", frames) })
            foreach (var name in objects)
            {
                var data = Call(com, path, name);
                if (data["NumberItems"] is 0) continue;
                var assigned = Strings(data, "LoadPat");
                if (assigned.Length != (int)data["NumberItems"]!) throw new InvalidDataException("Load count mismatch");
                foreach (var pattern in assigned) counts[pattern] = counts.GetValueOrDefault(pattern) + 1;
            }
        return new
        {
            counts = counts.Take(limit).ToDictionary(),
            unknown_patterns = counts.Keys.Except(patterns, CI).Take(limit),
            no_matching_assignment = patterns.Except(counts.Keys, CI).Take(limit),
            scope = "Joint forces and frame point/distributed loads only. Self-weight, automatic, area and other loads excluded."
        };
    }

    static object Combinations(CsiBridgeCom com, int limit)
    {
        var cases = Names(com, "LoadCases").ToHashSet(CI);
        var combos = Names(com, "RespCombo");
        var rows = new List<Row>();
        var errors = new HashSet<string>();
        foreach (var combo in combos)
        {
            var data = Call(com, "RespCombo.GetCaseList", combo);
            if (data["NumberItems"] is 0) continue;
            var names = Strings(data, "CName");
            var types = (List<object?>)data["CNameType"]!;
            var factors = (List<object?>)data["SF"]!;
            if (names.Length != (int)data["NumberItems"]! || types.Count != names.Length || factors.Count != names.Length)
                throw new InvalidDataException("Combination count mismatch");
            for (int i = 0; i < names.Length; i++)
            {
                if (types[i] is not (0 or 1)) errors.Add($"Unknown member type: {combo}");
                if (types[i] is 0 && !cases.Contains(names[i])) errors.Add($"Missing case: {names[i]}");
                rows.Add(new Row { ["ComboName"] = combo, ["CaseName"] = names[i], ["CaseType"] = types[i] is 1 ? "Combo" : "Case", ["ScaleFactor"] = factors[i] });
            }
        }
        var graph = rows.ToLookup(r => (string)r["ComboName"]!, CI);
        foreach (var key in combos) BridgeDemands.Expand(key, graph, errors);
        return new { count = combos.Count, members = rows.Count, issue_count = errors.Count, issues = errors.Take(limit) };
    }

    internal static bool Attention(Row row)
    {
        var type = row.GetValueOrDefault("Type")?.ToString();
        if (type != null && !CI.Equals(type, "Information") && !CI.Equals(type, "Info")) return true;
        var message = row.GetValueOrDefault("Message")?.ToString() ?? "";
        return !string.IsNullOrWhiteSpace(row.GetValueOrDefault("Error")?.ToString()) ||
            !string.IsNullOrWhiteSpace(row.GetValueOrDefault("Warning")?.ToString()) ||
            new[] { "warn", "error", "unstable", "instability", "converg", "singular", "failed" }
                .Any(term => message.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    internal static object SolverMessages(CsiBridgeCom com)
    {
        try
        {
            var rows = BridgeDemands.Table(com, "Analysis Messages");
            var attention = rows.Where(Attention).ToList();
            return new
            {
                available = rows.Count > 0,
                total = rows.Count,
                flagged_count = attention.Count,
                flagged = attention.Take(10),
                truncated = attention.Count > 10,
                scope = "Analysis Messages table, English keyword and severity screening. Review source messages."
            };
        }
        catch (Exception e) when (!StaExecutor.Token.IsCancellationRequested)
        {
            return new { available = false, reason = e.GetType().Name };
        }
    }

    static object Diagnostics(CsiBridgeCom com, bool design)
    {
        var inventory = com.Checked("DatabaseTables.GetAvailableTables").Outputs;
        var keys = CsiBridgeCom.RowsFromColumns(inventory, CsiBridgeCom.CountKey(inventory)).Select(r => (string)r["TableKey"]!);
        var results = new List<object>();
        var missing = new List<string>();
        bool empty = true;
        foreach (string key in keys)
        {
            bool Match(string term) => key.Contains(term, StringComparison.OrdinalIgnoreCase);
            if (design ? !Match("Design") || !(Match("Summary") || Match("Design Result Status") || Match("Design Results") || Match("Design Forces"))
                : !(Match("Analysis Messages") || Match("Analysis Warning") || Match("Analysis Log"))) continue;
            try
            {
                var rows = BridgeDemands.Table(com, key);
                if (rows.Count > 0) empty = false;
                var messages = rows.Where(r => r.Any(kv => kv.Key is "Message" or "Warning" or "Error" && !string.IsNullOrWhiteSpace(kv.Value?.ToString()))).ToArray();
                var flagged = design ? [] : rows.Where(Attention).ToArray();
                var ratios = rows.SelectMany(r => r.Where(kv => kv.Key is "Ratio" or "DCRatio" or "PMMRatio" or "ShearRatio")
                    .Select(kv => new { column = kv.Key, value = CsiBridgeTools.TryNumber(kv.Value?.ToString() ?? "", out var d) ? d : (double?)null, row = r }))
                    .Where(r => r.value != null).MaxBy(r => r.value);
                results.Add(new { table = key, count = rows.Count, message_count = messages.Length, flagged_count = flagged.Length, flagged = flagged.Take(20), sample = (design && messages.Length > 0 ? messages : rows.ToArray()).Take(20), governing_ratio = ratios });
            }
            catch (CsiError) { missing.Add(key); }
        }
        return new
        {
            tables = results,
            unavailable = missing,
            partial = empty || missing.Count > 0,
            cases = design ? null : Verification.Cases(com.Checked("Analyze.GetCaseStatus").Outputs),
            scope = design ? "Available design summaries and status tables only. Check source rows and result currency." : "CSI analysis message tables only. Missing tables do not imply a clean run.",
            provenance = com.BuildProvenance()
        };
    }
}
