using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

public static class CsiBridgeTools
{
    private static readonly Dictionary<string, int> ItemTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Object"] = 0, ["Element"] = 1, ["Group"] = 2, ["Selection"] = 3
    };

    private static readonly Dictionary<int, string> CaseStatusNames = new()
    {
        [1] = "not run", [2] = "could not start", [3] = "not finished", [4] = "finished"
    };

    private static readonly Dictionary<string, string> CommonResultAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["joint_displ"] = "JointDispl",
        ["joint_react"] = "JointReact",
        ["frame_force"] = "FrameForce",
        ["base_react"] = "BaseReact",
        ["modal_periods"] = "ModalPeriod",
        ["modal_participating_mass"] = "ModalParticipatingMassRatios",
        ["area_force_shell"] = "AreaForceShell",
        ["joint_accel"] = "JointAcc"
    };

    public static void RegisterAll(McpServer server, CsiBridgeCom com, CsiDocs docs)
    {
        var prod = com.ProductCfg;
        bool unified = com.UnifiedMode;
        StructuralTools.Register(server, com);
        NativeEvidence.Register(server, com);
        ResultControls.Register(server, com);
        RevisionTools.Register(server, com);
        EngineeringReport.Register(server, () => com.ProductCfg.Key);
        var designKinds = unified
            ? ProductConfig.All.SelectMany(p => p.DesignKinds).GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase)
            : prod.DesignKinds;
        var resultAliases = new Dictionary<string, string>(CommonResultAliases, StringComparer.OrdinalIgnoreCase);
        foreach (var cfg in unified ? ProductConfig.All : [prod])
            foreach (var kv in cfg.ExtraResultAliases) resultAliases[kv.Key] = kv.Value;

        var outDir = Environment.GetEnvironmentVariable("CSI_MCP_OUT")
            ?? Path.Combine(Path.GetTempPath(), $"{prod.Key}-mcp");

        ViewCapture.Register(server, com, outDir);
        ModelReview.Register(server, com, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "csix", "reviews"));

        Dictionary<string, object?> LimitRows(IReadOnlyList<Dictionary<string, object?>> rows, int maxRows, string? csvPath, string stem)
        {
            if (maxRows is < 1 or > 10000) throw new ArgumentException("Use max_rows from 1 to 10000");
            if (rows.Count <= maxRows && string.IsNullOrWhiteSpace(csvPath))
                return new() { ["count"] = rows.Count, ["rows"] = rows.ToList(), ["total_rows"] = rows.Count,
                    ["returned_rows"] = rows.Count, ["truncated"] = false, ["next_cursor"] = null };
            var path = string.IsNullOrWhiteSpace(csvPath)
                ? Path.Combine(outDir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.csv")
                : csvPath;
            var fields = rows.Count > 0 ? rows[0].Keys.ToList() : [];
            TableExport.Write(path, fields, rows.Select(r => fields.Select(f => TableExport.Text(r.GetValueOrDefault(f)))));
            return TableExport.Summary(rows.Count, rows.Take(Math.Min(maxRows, 50)).ToList(), path, "array");
        }

        Dictionary<string, object?> Provenance(JsonObject a)
        {
            var info = com.BuildProvenance();
            info["selection"] = a.Where(p => p.Key is "cases" or "load_cases" or "combos" or "name" or "function" or "group" or "table_key" or "bridge_name" or "request_name" or "cut_index" or "csv_path")
                .ToDictionary(p => p.Key, p => p.Value);
            return info;
        }

        // 1. Connection & Lifecycle
        var connectProps = new Dictionary<string, JsonObject>
        {
            ["mode"] = Str("attach or start", ["attach", "start"], "attach"),
            ["pid"] = Int("Optional process ID for attach"),
            ["program_path"] = Str($"Optional path to {(unified ? "CSI product" : com.ProductCfg.ProcessName)}.exe for start"),
            ["visible"] = Bool($"Whether the {(unified ? "CSI application" : com.Product)} window is visible on start", true),
            ["units"] = Str("Initial units when starting (e.g. kN_m_C, kip_ft_F)", null, "kN_m_C")
        };
        if (unified)
            connectProps["product"] = Str("CSI product to connect to (csibridge, sap2000, etabs)", ["csibridge", "sap2000", "etabs"]);
        server.AddTool(new McpToolDef
        {
            Name = "connect",
            Toolset = "core",
            ReadOnly = true,
            Description = $"Connect to {(unified ? "CSiBridge, SAP2000 or ETABS" : com.Product)}. Mode 'attach' prefers its active plugin, with COM fallback. " +
                          "Specify pid to choose an instance. Mode 'start' launches a new instance via COM. Returns status.",
            InputSchema = SchemaBuilder.Object(connectProps),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                if (GetStrOpt(args, "product") is string pName)
                    com.SwitchProduct(ProductConfig.Resolve(pName));
                return com.Connect(
                    GetStr(args, "mode", "attach"),
                    GetIntOpt(args, "pid"),
                    GetStrOpt(args, "program_path"),
                    GetBool(args, "visible", true),
                    GetStr(args, "units", "kN_m_C"));
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "disconnect",
            Toolset = "core",
            ReadOnly = true,
            Description = "Release the connection. close_app=true checkpoints and closes a server-started instance. For a locked bridge job, preserve_job_id checkpoints the unchanged disk model without saving pending edits.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["close_app"] = Bool("Close CSiBridge application if started by this server", false),
                ["preserve_job_id"] = Str("With close_app=true, preserve the matching locked BDB for resume. Unsaved changes are discarded.")
            }),
            Handler = args => com.Sta.RunAsync<object?>(() => com.Disconnect(GetBool(args, "close_app", false)))
        });

        server.AddTool(new McpToolDef
        {
            Name = "status",
            Toolset = "core",
            ReadOnly = true,
            Idempotent = true,
            Description = "Connection state, install directory, OAPI and program version, model file, present and database units, lock state.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() => com.Status())
        });

        server.AddTool(new McpToolDef
        {
            Name = "open_model",
            Description = $"Open an existing {prod.DisplayName} model file ({prod.AllExtensions}).",
            InputSchema = SchemaBuilder.Object(new() { ["path"] = Str("Full path to the model file") }, ["path"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                // A brand-new ETABS process can still have its default imperial database
                // despite metric display units. Initialize only on confirmed replacement
                // of an unsaved, gateway-started session, never on an attached model.
                if (com.ProductCfg.IsEtabs && com.Status() is var current && current["started_here"] is true &&
                    string.IsNullOrWhiteSpace((string?)current["model_file"]))
                {
                    var units = (string?)current["present_units"] ?? throw new CsiError("Unknown startup units");
                    com.Checked("InitializeNewModel", new Dictionary<string, object?> { ["Units"] = CsiBridgeCom.Units[units] });
                    com.Checked("File.NewBlank");
                }
                com.Checked("File.OpenFile", new Dictionary<string, object?> { ["FileName"] = RequireStr(args, "path") });
                com.InvalidateMetadataCache();
                return com.Status();
            })
        });

        var blankSchema = SchemaBuilder.Object(new() { ["units"] = Str("Units code", null, "kN_m_C") });
        if (prod.IsEtabs || unified) blankSchema["properties"]!["grid"] = SchemaBuilder.Object(new()
        {
            ["NumberStorys"] = Int("Story count"), ["TypicalStoryHeight"] = Num("Typical story height"),
            ["BottomStoryHeight"] = Num("Bottom story height"), ["NumberLinesX"] = Int("X grid lines"),
            ["NumberLinesY"] = Int("Y grid lines"), ["SpacingX"] = Num("X spacing"), ["SpacingY"] = Num("Y spacing")
        });
        server.AddTool(new McpToolDef
        {
            Name = "new_blank_model",
            Description = "Start a new blank model in the given units (e.g. kN_m_C, kN_mm_C, kip_ft_F). Discards unsaved changes.",
            InputSchema = blankSchema,
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var u = GetStr(args, "units", "kN_m_C");
                if (!CsiBridgeCom.Units.TryGetValue(u, out var code))
                    throw new CsiError($"Unknown units {u}");
                com.Checked("InitializeNewModel", new Dictionary<string, object?> { ["Units"] = code });
                if (args["grid"] is JsonObject grid) com.Checked("File.NewGridOnly", grid);
                else com.Checked("File.NewBlank");
                com.InvalidateMetadataCache();
                return com.Status();
            })
        });

        if (prod.IsBridge || unified)
        server.AddTool(new McpToolDef
        {
            Name = "new_bridge_model",
            Description = "Create a new parametric bridge model via BridgeModeler_1.NewBridgeModel (layout line, deck section, abutments, bents, bridge object). " +
                          "Use api_doc('BridgeModeler_1.NewBridgeModel') for SectionType enum options.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["units"] = Str("Units before creating the bridge model", null, "kN_m_C"),
                ["start_station"] = Num("Start station along layout line", 0.0),
                ["initial_bearing"] = Str("Initial bearing string (e.g. 'N90E' or 'S624355E')", null, "N90E"),
                ["grade"] = Num("Longitudinal grade (%)", 0.0),
                ["skew"] = Str("Support skew string ('Default', 'DefaultX', or bearing like 'S624355E')", null, "Default"),
                ["radius"] = Num("Horizontal curve radius (0 for straight)", 0.0),
                ["superelevation"] = Num("Superelevation (%)", 0.0),
                ["span_lengths"] = ArrayOf("number", "Array of span lengths in present units (e.g. [30, 42, 30])"),
                ["section_type"] = Int("Deck section type 2..16 (2=Concrete Box Vertical, 3=Sloped, 7=Tee, 8=Flat Slab, 9=Steel I, 11=Precast I, 13=Box Advanced, 14=Steel U)", 2)
            }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var u = GetStr(args, "units", "kN_m_C");
                if (!CsiBridgeCom.Units.TryGetValue(u, out var code)) throw new ArgumentException("Invalid units");
                com.Checked("InitializeNewModel", new Dictionary<string, object?> { ["Units"] = code });

                double[] spans = args["span_lengths"] is JsonArray ja && ja.Count > 0
                    ? ja.Select(x => x!.GetValue<double>()).ToArray()
                    : [30.0];

                var p = new Dictionary<string, object?>
                {
                    ["StartStation"] = GetNum(args, "start_station", 0.0),
                    ["InitialBearing"] = GetStr(args, "initial_bearing", "N90E"),
                    ["Grade"] = GetNum(args, "grade", 0.0),
                    ["Skew"] = GetStr(args, "skew", "Default"),
                    ["Radius"] = GetNum(args, "radius", 0.0),
                    ["Superelevation"] = GetNum(args, "superelevation", 0.0),
                    ["SpanLength"] = spans,
                    ["SectionType"] = GetInt(args, "section_type", 2)
                };
                var res = com.Checked("BridgeModeler_1.NewBridgeModel", p);
                com.InvalidateMetadataCache();
                return new Dictionary<string, object?> { ["result"] = res, ["status"] = com.Status() };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "save_model",
            Description = $"Save the model to the given full path ({prod.FileExt}). The path is mandatory.",
            InputSchema = SchemaBuilder.Object(new() { ["path"] = Str($"Full {prod.FileExt} file path") }, ["path"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var path = RequireStr(args, "path");
                com.Checked("File.Save", new Dictionary<string, object?> { ["FileName"] = path });
                var saved = new Dictionary<string, object?> { ["saved"] = path };
                com.SavedAnalysis = null;
                if (com.ProductCfg.IsBridge && com.AnalyzedRevision == com.ModelRevision)
                {
                    try { com.SavedAnalysis = new(path, BridgeEvidence.Inventory(path)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CsiError)
                    {
                        saved["batch_verification_warning"] = ex.Message;
                    }
                }
                return saved;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "set_units",
            Description = "Set present units: lb_in_F, lb_ft_F, kip_in_F, kip_ft_F, kN_mm_C, kN_m_C, kgf_mm_C, kgf_m_C, N_mm_C, N_m_C, Ton_mm_C, Ton_m_C, kN_cm_C, kgf_cm_C, N_cm_C, Ton_cm_C.",
            InputSchema = SchemaBuilder.Object(new() { ["units"] = Str("Units name") }, ["units"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var u = RequireStr(args, "units");
                if (!CsiBridgeCom.Units.TryGetValue(u, out var code))
                    throw new CsiError($"Unknown units {u}");
                com.Checked("SetPresentUnits", new Dictionary<string, object?> { ["Units"] = code });
                return new Dictionary<string, object?> { ["present_units"] = u };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "set_model_locked",
            Description = "Lock or unlock the model (SetModelIsLocked). Unlocking deletes analysis results so the model can be edited.",
            InputSchema = SchemaBuilder.Object(new() { ["locked"] = Bool("true to lock, false to unlock") }, ["locked"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var locked = GetBool(args, "locked", false);
                com.Checked("SetModelIsLocked", new Dictionary<string, object?> { ["Lockit"] = locked });
                com.InvalidateMetadataCache();
                return new Dictionary<string, object?> { ["model_locked"] = locked };
            })
        });

        // 2. CSiBridge Parametric Bridge Modeler Tools (CSiBridge only)
        if (prod.IsBridge || unified)
        {
        server.AddTool(new McpToolDef
        {
            Name = "bridge_summary",
            Toolset = "bridge",
            ReadOnly = true,
            Idempotent = true,
            Description = "Complete overview of CSiBridge model components: bridge objects (with layout lines, span layout, pending changes), " +
                          "layout lines, deck sections, variations, diaphragms, splices, bearings, restrainers, soil profiles, foundation springs, " +
                          "abutments, bents, lanes, vehicles, vehicle classes, and active bridge design/rating/seismic codes.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                var bridgeNames = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetNameList");
                if (bridgeNames.Count == 0)
                    bridgeNames = SafeNameList(com, "BridgeObj.GetNameList");

                var pending = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var lockedObjs = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsLockedForUpdate")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var bridges = new List<Dictionary<string, object?>>();
                foreach (var name in bridgeNames)
                {
                    var item = new Dictionary<string, object?>
                    {
                        ["name"] = name,
                        ["pending_changes"] = pending.Contains(name),
                        ["locked_for_update"] = lockedObjs.Contains(name)
                    };
                    try
                    {
                        var ll = com.Invoke("BridgeModeler_1.BridgeObject.GetLayoutLine", new Dictionary<string, object?> { ["Name"] = name }).Outputs;
                        item["layout_line"] = ll.Values.OfType<string>().FirstOrDefault();
                    }
                    catch { }
                    try
                    {
                        var spans = com.Invoke("BridgeModeler_1.BridgeObject.GetSpanLayout", new Dictionary<string, object?> { ["Name"] = name }).Outputs;
                        item["span_layout"] = spans;
                    }
                    catch { }
                    bridges.Add(item);
                }

                return new Dictionary<string, object?>
                {
                    ["bridge_objects"] = bridges,
                    ["layout_lines"] = SafeNameList(com, "BridgeModeler_1.LayoutLine.GetNameList"),
                    ["deck_sections"] = SafeNameList(com, "BridgeModeler_1.DeckSection.GetNameList"),
                    ["variations"] = SafeNameList(com, "BridgeModeler_1.Variation.GetNameList"),
                    ["diaphragms"] = SafeNameList(com, "BridgeModeler_1.Diaphragm.GetNameList"),
                    ["splices"] = SafeNameList(com, "BridgeModeler_1.Splice.GetNameList"),
                    ["bearings"] = SafeNameList(com, "BridgeModeler_1.Bearing.GetNameList"),
                    ["restrainers"] = SafeNameList(com, "BridgeModeler_1.Restrainer.GetNameList"),
                    ["soil_profiles"] = SafeNameList(com, "BridgeModeler_1.SoilProfile.GetNameList"),
                    ["foundation_springs"] = SafeNameList(com, "BridgeModeler_1.FoundationSpring.GetNameList"),
                    ["abutments"] = SafeNameList(com, "BridgeModeler_1.Abutment.GetNameList"),
                    ["bents"] = SafeNameList(com, "BridgeModeler_1.Bent.GetNameList"),
                    ["lanes"] = SafeNameList(com, "BridgeModeler_1.Lane.GetNameList"),
                    ["vehicles"] = SafeNameList(com, "BridgeModeler_1.Vehicle.GetNameList"),
                    ["vehicle_classes"] = SafeNameList(com, "BridgeModeler_1.VehicleClass.GetNameList"),
                    ["design_codes"] = new Dictionary<string, object?>
                    {
                        ["superstructure"] = SafeCode(com, "BridgeDesign.GetCodeSuper"),
                        ["substructure"] = SafeCode(com, "BridgeDesign.GetCodeSubStructure"),
                        ["rating"] = SafeCode(com, "BridgeDesign.GetCodeRating"),
                        ["seismic"] = SafeCode(com, "BridgeDesign.GetCodeSeismic")
                    }
                };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "update_bridge_object",
            Description = "Update the linked structural analysis model of a Bridge Object (spine, area, or solid) after Bridge Modeler edits. " +
                          "If same_parameters=true, calls BridgeModeler_1.BridgeObject.UpdateWithSameParameters; otherwise calls Update.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["name"] = Str("Bridge object name"),
                ["same_parameters"] = Bool("Reuse existing update parameters (UpdateWithSameParameters)", true),
                ["action"] = Int("1 update linked model, 2 clear, 3 unlink, 4 clear and recreate", 1),
                ["model_type"] = Int("1 spine, 2 area, 3 solid, used when same_parameters=false", 1),
                ["submesh_size"] = Num("Maximum submesh size in present units", 1.5),
                ["max_deck_segment_length"] = Num("Max deck segment length", 3.0),
                ["max_cap_segment_length"] = Num("Max cap beam segment length", 3.0),
                ["max_column_segment_length"] = Num("Max column segment length", 3.0),
                ["apply_area_prop_modifier"] = Bool("Apply area property modifier", false),
                ["mesh_slab_at_steel_girders"] = Bool("Mesh slab at critical steel I-girder locations", false)
            }, ["name"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                com.RequireModelUnlocked("updating a bridge object");
                var name = RequireStr(args, "name");
                var action = GetInt(args, "action", 1);
                if (action is < 1 or > 4) throw new ArgumentException("action must be 1 through 4");
                InvokeResult Update(string method, Dictionary<string, object?> parameters)
                {
                    var result = com.Checked("BridgeModeler_1.BridgeObject." + method, parameters);
                    com.InvalidateMetadataCache();
                    return result;
                }
                if (GetBool(args, "same_parameters", true))
                {
                    return Update("UpdateWithSameParameters", new Dictionary<string, object?>
                    {
                        ["Name"] = name,
                        ["Action"] = action
                    });
                }

                int modelType = GetInt(args, "model_type", 1);
                if (modelType is < 1 or > 3) throw new ArgumentException("model_type must be 1 through 3");
                return Update("Update", new Dictionary<string, object?>
                {
                    ["Name"] = name,
                    ["Action"] = action,
                    ["ModelType"] = modelType,
                    ["SubmeshSize"] = GetNum(args, "submesh_size", 1.5),
                    ["ApplyAreaPropModifier"] = GetBool(args, "apply_area_prop_modifier", false),
                    ["MaxDeckSegmentLength"] = GetNum(args, "max_deck_segment_length", 3.0),
                    ["MaxCapSegmentLength"] = GetNum(args, "max_cap_segment_length", 3.0),
                    ["MaxColumnSegmentLength"] = GetNum(args, "max_column_segment_length", 3.0),
                    ["MeshSlabAtCriticalSteelIGirderLocations"] = GetBool(args, "mesh_slab_at_steel_girders", false)
                });
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "list_bridge_design_jobs", Toolset = "bridge", ReadOnly = true,
            Description = "List local bridge jobs, state and last verified batch without opening CSI.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => Task.FromResult<object?>(BridgeJob.List())
        });
        server.AddTool(new McpToolDef
        {
            Name = "export_bridge_design_diagnostics", Toolset = "bridge", ReadOnly = true,
            Description = "Export provisional per-batch controls from an inactive local job to new JSON and CSV files. No CSI connection, combined envelope or design verdict.",
            InputSchema = SchemaBuilder.Object(new() { ["job_id"] = Str("Job ID from list_bridge_design_jobs") }, ["job_id"]),
            Handler = a => Task.FromResult<object?>(BridgeDiagnostics.Export(RequireStr(a, "job_id")))
        });
        server.AddTool(new McpToolDef
        {
            Name = "get_bridge_envelope", Toolset = "bridge", ReadOnly = true, Idempotent = true,
            Description = "Read provisional controls for one verified batch of an inactive local bridge job. Exact native text filters. No combined envelope or design verdict.",
            InputSchema = SchemaBuilder.Object(new() {
                ["job_id"]=Str("Retained local bridge job ID"), ["batch"]=SchemaBuilder.Int("One-based verified batch"),
                ["request"]=Str("Exact design request"), ["station"]=Str("Exact native station text"),
                ["side"]=Str("Native station side"), ["girder"]=Str("Exact girder name"),
                ["part"]=Str("Girder part"), ["point"]=Str("Stress point"),
                ["field"]=Str("DemandMin, DemandMax, StressMin, StressMax or DCRatio"),
                ["cursor"]=SchemaBuilder.Int("Zero-based result offset",0), ["limit"]=SchemaBuilder.Int("1..100",20)
            }, ["job_id","batch"]),
            Handler = a => Task.FromResult<object?>(BridgeDiagnostics.Envelope(RequireStr(a,"job_id"),a))
        });
        foreach (string action in new[] { "get_bridge_design_job", "cleanup_bridge_design_job" })
        {
            bool cleanup = action == "cleanup_bridge_design_job";
            server.AddTool(new McpToolDef
            {
                Name = action, Toolset = "bridge", ReadOnly = !cleanup,
                Description = cleanup ? "Remove unchanged scratch models for an inactive job with confirm_destructive. Keep results and logs."
                    : "Inspect a local job manifest, batch evidence and recovery instructions without opening CSI.",
                InputSchema = SchemaBuilder.Object(new() { ["job_id"] = Str("Job ID from list_bridge_design_jobs") }, ["job_id"]),
                Handler = a => Task.FromResult<object?>(cleanup ? BridgeJob.Cleanup(RequireStr(a, "job_id")) : BridgeJob.Inspect(RequireStr(a, "job_id")))
            });
        }
        foreach (string toolName in new[] { "start_bridge_design_job", "resume_bridge_design_job", "cancel_bridge_design_job" })
        {
            bool resume = toolName == "resume_bridge_design_job", cancel = toolName == "cancel_bridge_design_job";
            var properties = new Dictionary<string,JsonObject>();
            if (resume || cancel) properties["job_id"] = Str("Exact local job ID");
            if (!cancel)
            {
                properties["name"] = Str("Bridge name in the connected saved model");
                properties["batch_timeout_sec"] = SchemaBuilder.Int("Native deadline in seconds",300);
            }
            server.AddTool(new McpToolDef
            {
                Name = toolName, Toolset = "bridge",
                Description = cancel ? "Request cooperative cancellation of one active local job. Check its status for termination." :
                    resume ? "Start a new job from retained verified batches after checking identity, plan and output hashes." :
                    "Start sequential background design from an analyzed in-place save. Poll get_bridge_design_job.",
                InputSchema = SchemaBuilder.Object(properties, cancel ? ["job_id"] : resume ? ["job_id","name"] : ["name"]),
                Handler = a => cancel ? Task.FromResult<object?>(BridgeJob.Cancel(RequireStr(a,"job_id"))) :
                    BridgeBatches.Run(com,RequireStr(a,"name"),(int?)a["batch_timeout_sec"] ?? 300,
                        background:true,resume:resume ? RequireStr(a,"job_id") : null)
            });
        }
        server.AddTool(new McpToolDef
        {
            Name = "run_bridge_design_batches", Toolset = "bridge",
            Description = "Run concrete box, tee or precast I design on temporary copies of the last saved BDB. Uses the named bridge and its requested station ranges. Requires confirm_execution, run_analysis and an in-place save_model in this session. Allow 1800s tool timeout. Separate envelopes, no structural pass verdict.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["name"] = Str("Exact bridge object name"),
                ["batch_timeout_sec"] = SchemaBuilder.Int("Deadline per native design, 1..3600 seconds, default 300")
            }, ["name"]),
            Handler = args => BridgeBatches.Run(com, RequireStr(args,"name"), (int?)args["batch_timeout_sec"] ?? 300)
        });

        foreach (var tool in new[] { "audit_bridge_demands", "validate_bridge_design" })
        {
            server.AddTool(new McpToolDef
            {
                Name = tool, Toolset = "bridge", ReadOnly = true, Idempotent = true,
                Description = tool == "audit_bridge_demands"
                    ? "Inspect one bridge's superstructure requests, demand sets, staged Mdnc and combination dependencies."
                    : "Check superstructure demands, pending bridge updates, enabled requests and finished analysis cases before design.",
                InputSchema = SchemaBuilder.Object(new() { ["name"] = Str("Bridge object name") }, ["name"]),
                Handler = args => com.Sta.RunAsync<object?>(() => BridgeDemands.Inspect(com, RequireStr(args, "name"), tool == "validate_bridge_design"))
            });
        }

        server.AddTool(new McpToolDef
        {
            Name = "generate_default_bridge_loads",
            Description = "Generate default bridge cases and requests. Set generate_nllc=true for staged composite steel. Check output warnings and audit_bridge_demands before analysis.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["name"] = Str("Bridge object name"),
                ["generate_nllc"] = Bool("Generate nonlinear staged-construction load cases (set true for composite steel/precast girder bridges so non-composite Mdnc demands are defined)", false),
                ["generate_wlc"] = Bool("Generate wind load cases", false),
                ["generate_super_design_req"] = Bool("Generate superstructure design requests", true),
                ["generate_super_rating_req"] = Bool("Generate superstructure rating requests", false),
                ["generate_tendon_design_req"] = Bool("Generate tendon design requests", false)
            }, ["name"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                com.RequireModelUnlocked("generating bridge load cases and requests");
                var warning = GetBool(args, "generate_nllc", false) ? null : BridgeDemands.Warning(com, RequireStr(args, "name"));
                // CSI can move requests that belong to another bridge instead of adding a new set.
                var owners = BridgeDemands.Owners(com);
                var result = com.Checked("BridgeModeler_1.DefaultBridgeLoadCasesAndRequests", new Dictionary<string, object?>
                {
                    ["Name"] = RequireStr(args, "name"),
                    ["GenerateNLLC"] = GetBool(args, "generate_nllc", false),
                    ["GenerateWLC"] = GetBool(args, "generate_wlc", false),
                    ["GenerateSuperDesignReq"] = GetBool(args, "generate_super_design_req", true),
                    ["GenerateSuperRatingReq"] = GetBool(args, "generate_super_rating_req", false),
                    ["GenerateTendonDesignReg"] = GetBool(args, "generate_tendon_design_req", false)
                });
                com.InvalidateMetadataCache();
                var warnings = new List<string>();
                if (warning != null) warnings.Add(warning);
                if (BridgeDemands.Moved(owners, BridgeDemands.Owners(com)) is { } moved) warnings.Add(moved);
                if (warnings.Count > 0) result.Outputs["warnings"] = warnings.ToArray();
                return result;
            })
        });
        } // end IsBridge

        // ETABS-specific Stories Tool
        if (prod.IsEtabs || unified)
        {
            server.AddTool(new McpToolDef
            {
                Name = "stories",
                Toolset = "core",
                ReadOnly = true,
                Idempotent = true,
                Description = "ETABS story data: name, elevation, height, master story, similar to, splice (in present units).",
                InputSchema = SchemaBuilder.Object(),
                Handler = _ => com.Sta.RunAsync<object?>(() =>
                {
                    var outDict = com.Checked("Story.GetStories_2").Outputs;
                    int n = Convert.ToInt32(outDict.GetValueOrDefault("NumberStories") ?? 0, CultureInfo.InvariantCulture);
                    return new Dictionary<string, object?>
                    {
                        ["base_elevation"] = outDict.GetValueOrDefault("BaseElevation"),
                        ["count"] = n,
                        ["present_units"] = com.GetPresentUnitsName(),
                        ["stories"] = CsiBridgeCom.RowsFromColumns(outDict, "NumberStories")
                    };
                })
            });
        }

        // 3. Load Patterns & Load Cases
        server.AddTool(new McpToolDef
        {
            Name = "list_load_patterns",
            Toolset = "bridge",
            ReadOnly = true,
            Idempotent = true,
            Description = "List all load patterns with their load type, self-weight multiplier, and auto seismic/wind codes.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                var names = SafeNameList(com, "LoadPatterns.GetNameList");
                var rows = new List<Dictionary<string, object?>>();
                foreach (var n in names)
                {
                    var row = new Dictionary<string, object?> { ["name"] = n };
                    try { row["load_type"] = com.Invoke("LoadPatterns.GetLoadType", new Dictionary<string, object?> { ["Name"] = n }).Outputs.GetValueOrDefault("MyType"); } catch { }
                    try { row["self_wt_multiplier"] = com.Invoke("LoadPatterns.GetSelfWTMultiplier", new Dictionary<string, object?> { ["Name"] = n }).Outputs.GetValueOrDefault("SelfWTMultiplier"); } catch { }
                    try { row["auto_seismic_code"] = com.Invoke("LoadPatterns.GetAutoSeismicCode", new Dictionary<string, object?> { ["Name"] = n }).Outputs.GetValueOrDefault("CodeName"); } catch { }
                    try { row["auto_wind_code"] = com.Invoke("LoadPatterns.GetAutoWindCode", new Dictionary<string, object?> { ["Name"] = n }).Outputs.GetValueOrDefault("CodeName"); } catch { }
                    rows.Add(row);
                }
                return new Dictionary<string, object?> { ["count"] = rows.Count, ["load_patterns"] = rows };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "list_load_cases",
            Toolset = "bridge",
            ReadOnly = true,
            Idempotent = true,
            Description = "List all load cases (Static, Nonlinear, Staged Construction, Moving Load, Modal, Response Spectrum, Time History, Buckling, etc.) with their types and analysis run status.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                var statusMap = Verification.Cases(com.Checked("Analyze.GetCaseStatus").Outputs);
                var names = Engineering.Names(com, "LoadCases.GetNameList");
                var rows = new List<Dictionary<string, object?>>();
                foreach (var n in names)
                {
                    var row = new Dictionary<string, object?>
                    {
                        ["name"] = n,
                        ["status"] = statusMap.TryGetValue(n, out int code) ? CaseStatusNames[code] : "unknown"
                    };
                    try
                    {
                        var t = com.Invoke("LoadCases.GetTypeOAPI_1", new Dictionary<string, object?> { ["Name"] = n }).Outputs;
                        foreach (var kv in t) row[kv.Key] = kv.Value;
                    }
                    catch { }
                    rows.Add(row);
                }
                return new Dictionary<string, object?> { ["count"] = rows.Count, ["load_cases"] = rows };
            })
        });

        // 4. Analysis & Design
        server.AddTool(new McpToolDef
        {
            Name = "run_analysis",
            Description = "Run structural analysis. With cases, only those load cases are run; otherwise current run flags are used. Model must be saved first.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["cases"] = ArrayOf("string", "Optional list of load case names to run"),
                ["detail"] = Str("Output verbosity: 'summary' (compact counts) or 'full' (every case status)", ["summary", "full"], "full")
            }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var cases = GetStrList(args, "cases");
                Dictionary<string, bool> ReadFlags() => Verification.RunFlags(com.Checked("Analyze.GetRunCaseFlag").Outputs);
                var flags = ReadFlags();
                var selected = Verification.SelectCases(flags, cases);
                if (cases != null)
                {
                    var requested = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var (name, enabled) in flags)
                    {
                        bool run = requested.Contains(name);
                        if (run != enabled)
                            com.Checked("Analyze.SetRunCaseFlag", new Dictionary<string, object?> { ["Name"] = name, ["Run"] = run });
                    }
                    var actual = ReadFlags();
                    if (!flags.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(actual.Keys) ||
                        !requested.SetEquals(actual.Where(pair => pair.Value).Select(pair => pair.Key)))
                        throw new CsiError("Run flags differ from the requested cases. Review current flags before retrying.",
                            CsiErrorCode.VERIFICATION_FAILED);
                }

                var sw = Stopwatch.StartNew();
                com.SavedAnalysis = null;
                McpServer.ReportProgress(1, 2, $"Running {com.Product} analysis ({selected.Count} cases)...");
                com.Checked("Analyze.RunAnalysis");
                McpServer.ReportProgress(2, 2, $"Analysis finished in {sw.Elapsed.TotalSeconds:F1}s");
                sw.Stop();
                com.InvalidateMetadataCache();

                var outDict = com.Checked("Analyze.GetCaseStatus").Outputs;
                var statuses = Verification.Cases(outDict);
                Verification.RequireFinished(statuses, selected);
                com.AnalyzedRevision = com.ModelRevision;
                var res = new Dictionary<string, object?>
                {
                    ["elapsed_s"] = Math.Round(sw.Elapsed.TotalSeconds, 1),
                    ["total_cases"] = statuses.Count,
                    ["finished"] = statuses.Values.Count(c => c == 4),
                    ["failed"] = statuses.Values.Count(c => c is 2 or 3),
                    ["not_run"] = statuses.Values.Count(c => c == 1),
                    ["selected_cases"] = selected,
                    ["solver_messages"] = StructuralTools.SolverMessages(com),
                    ["provenance"] = Provenance(args)
                };
                if (cases != null)
                {
                    res["requested_cases_finished"] = true;
                    res["incomplete_requested_cases"] = Array.Empty<string>();
                }
                if (GetStr(args, "detail", "full") == "full")
                    res["cases"] = statuses.ToDictionary(pair => pair.Key, pair => CaseStatusNames[pair.Value]);
                return res;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "run_design",
            Description = $"Run a design check ({string.Join(", ", designKinds.Keys)}) with the code and preferences already set in the model. Returns matching design result table keys.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["kind"] = Str("Design kind", designKinds.Keys.ToArray())
            }, ["kind"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var kind = RequireStr(args, "kind");
                if (!com.ProductCfg.DesignKinds.TryGetValue(kind, out var spec))
                    throw new CsiError($"Unknown design kind '{kind}' for {com.Product}, use one of [{string.Join(", ", com.ProductCfg.DesignKinds.Keys)}]");

                com.Checked($"{spec.Obj}.{spec.StartMethod}");
                var outDict = com.Invoke("DatabaseTables.GetAvailableTables").Outputs;
                var keys = (CsiBridgeCom.Pick(outDict, "key") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                var matching = keys.Where(k => k.Contains(spec.TableWord, StringComparison.OrdinalIgnoreCase)).ToList();
                return new Dictionary<string, object?> { ["design"] = kind, ["result_tables"] = matching, ["provenance"] = Provenance(args), ["design_verified"] = false };
            })
        });

        if (prod.IsBridge || unified)
        server.AddTool(new McpToolDef
        {
            Name = "bridge_design_codes",
            Description = "Read or update active CSiBridge superstructure, substructure, rating, and seismic design codes, and list configured bridge design requests.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["superstructure_code"] = Str("Optional new superstructure design code name"),
                ["substructure_code"] = Str("Optional new substructure design code name"),
                ["rating_code"] = Str("Optional new superstructure rating code name"),
                ["seismic_code"] = Str("Optional new bridge seismic design code name")
            }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var super = GetStrOpt(args, "superstructure_code");
                var sub = GetStrOpt(args, "substructure_code");
                var rating = GetStrOpt(args, "rating_code");
                var seismic = GetStrOpt(args, "seismic_code");

                if (!string.IsNullOrWhiteSpace(super)) com.Checked("BridgeDesign.SetCodeSuper", new Dictionary<string, object?> { ["CodeName"] = super });
                if (!string.IsNullOrWhiteSpace(sub)) com.Checked("BridgeDesign.SetCodeSubStructure", new Dictionary<string, object?> { ["CodeName"] = sub });
                if (!string.IsNullOrWhiteSpace(rating)) com.Checked("BridgeDesign.SetCodeRating", new Dictionary<string, object?> { ["CodeName"] = rating });
                if (!string.IsNullOrWhiteSpace(seismic)) com.Checked("BridgeDesign.SetCodeSeismic", new Dictionary<string, object?> { ["CodeName"] = seismic });

                return new Dictionary<string, object?>
                {
                    ["superstructure_code"] = SafeCode(com, "BridgeDesign.GetCodeSuper"),
                    ["substructure_code"] = SafeCode(com, "BridgeDesign.GetCodeSubStructure"),
                    ["rating_code"] = SafeCode(com, "BridgeDesign.GetCodeRating"),
                    ["seismic_code"] = SafeCode(com, "BridgeDesign.GetCodeSeismic"),
                    ["design_requests"] = SafeNameList(com, "BridgeDesign.Request.GetNameList")
                };
            })
        });

        // 5. Database Tables
        server.AddTool(new McpToolDef
        {
            Name = "list_tables",
            Toolset = "tables",
            ReadOnly = true,
            Idempotent = true,
            Description = "List database tables. available_only=true lists only tables with data in the current model. contains filters table keys (case insensitive).",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["available_only"] = Bool("Only tables with data in current model", true),
                ["contains"] = Str("Optional case-insensitive filter substring")
            }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var fn = GetBool(args, "available_only", true) ? "DatabaseTables.GetAvailableTables" : "DatabaseTables.GetAllTables";
                var outDict = com.Checked(fn).Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(outDict, CsiBridgeCom.CountKey(outDict));
                var contains = GetStrOpt(args, "contains");
                if (!string.IsNullOrWhiteSpace(contains))
                    rows = rows.Where(r => (CsiBridgeCom.Pick(r, "key")?.ToString() ?? "").Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();

                return new Dictionary<string, object?> { ["count"] = rows.Count, ["tables"] = rows };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "table_fields",
            Toolset = "tables",
            ReadOnly = true,
            Idempotent = true,
            Description = "Fields (columns) of a database table, with units and whether each is importable (editable).",
            InputSchema = SchemaBuilder.Object(new() { ["table_key"] = Str("Database table key") }, ["table_key"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var key = RequireStr(args, "table_key");
                var cacheKey = $"{com.ModelRevision}|{com.ModelFile()}|{com.GetPresentUnitsName()}|{key}";
                if (com.TryGetCachedTableFields(cacheKey, out var cached))
                {
                    return new Dictionary<string, object?> { ["table"] = key, ["cached"] = true, ["fields"] = cached };
                }
                var outDict = com.Checked("DatabaseTables.GetAllFieldsInTable", new Dictionary<string, object?> { ["TableKey"] = key }).Outputs;
                var fields = CsiBridgeCom.RowsFromColumns(outDict, CsiBridgeCom.CountKey(outDict));
                com.SetCachedTableFields(cacheKey, fields);
                return new Dictionary<string, object?>
                {
                    ["table"] = key,
                    ["cached"] = false,
                    ["fields"] = fields
                };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "get_table",
            Toolset = "tables",
            ReadOnly = true,
            Idempotent = true,
            Description = "Read a database table as rows. Above max_rows (or when csv_path is given) writes full CSV and returns first rows.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["table_key"] = Str("Database table key"),
                ["fields"] = ArrayOf("string", "Optional column filter"),
                ["group"] = Str("Group name", null, "All"),
                ["load_cases"] = ArrayOf("string", "Optional load cases selected for display"),
                ["combos"] = ArrayOf("string", "Optional load combinations selected for display"),
                ["filter"] = SchemaBuilder.Object(),
                ["sort_by"] = Str("Optional column name to sort rows by (numeric-aware)"),
                ["descending"] = Bool("Sort descending when sort_by is set", false),
                ["cursor"] = Int("Row offset for pagination (default 0)", 0),
                ["max_rows"] = Int("Maximum rows to inline before writing CSV", 500),
                ["csv_path"] = Str("Optional explicit CSV output path")
            }, ["table_key"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var tableKey = RequireStr(args, "table_key");
                var loadCases = GetStrList(args, "load_cases");
                var combos = GetStrList(args, "combos");
                using var caseFilter = TableSelection.Use(com, "Cases", loadCases);
                using var comboFilter = TableSelection.Use(com, "Combinations", combos);

                var fields = GetStrList(args, "fields");
                // Sorting needs every row. Other explicit exports can stream from CSI's own file.
                if (GetStrOpt(args, "csv_path") is { Length: > 0 } target && GetStrOpt(args, "sort_by") is null &&
                    TableExport.Native(com, tableKey, fields, GetStr(args, "group", "All"), args["filter"] as JsonObject,
                        Math.Min(GetInt(args, "max_rows", 500), 50), target) is { } streamed)
                {
                    streamed["table"] = tableKey;
                    streamed["provenance"] = Provenance(args);
                    return streamed;
                }
                var outDict = com.Checked("DatabaseTables.GetTableForDisplayArray", new Dictionary<string, object?>
                {
                    ["TableKey"] = tableKey,
                    ["FieldKeyList"] = (fields is { Count: > 0 } ? fields : [""]).ToArray(),
                    ["GroupName"] = GetStr(args, "group", "All")
                }).Outputs;

                var cols = (CsiBridgeCom.Pick(outDict, "included") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                var data = CsiBridgeCom.Pick(outDict, "tabledata") as List<object?> ?? [];
                var num = Convert.ToInt32(CsiBridgeCom.Pick(outDict, "number") ?? 0);
                var rows = CsiBridgeCom.ViewFromFlat(cols, data, num);
                if (args["filter"] != null || args["sort_by"] != null)
                    rows = ApplyRowFilterAndSort(rows.ToList(), args["filter"] as JsonObject, GetStrOpt(args, "sort_by"), GetBool(args, "descending", false));

                int totalFiltered = rows.Count;
                int cursor = Math.Max(0, GetInt(args, "cursor", 0));
                int maxRows = GetInt(args, "max_rows", 500);
                string? csvPath = GetStrOpt(args, "csv_path");

                Dictionary<string, object?> res;
                if (args.ContainsKey("cursor") && string.IsNullOrWhiteSpace(csvPath))
                {
                    res = Page(rows, cursor, maxRows);
                }
                else
                {
                    var stem = new string(tableKey.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
                    if (stem.Length > 60) stem = stem[..60];
                    res = LimitRows(rows, maxRows, csvPath, stem);
                    if (totalFiltered > maxRows && string.IsNullOrWhiteSpace(csvPath))
                        res["next_cursor"] = Math.Min(maxRows, 50);
                }

                res["total_rows"] = totalFiltered;
                res["returned_rows"] = ((List<Dictionary<string, object?>>)res["rows"]!).Count;
                res.TryAdd("truncated", false);
                res.TryAdd("next_cursor", null);
                res["table"] = tableKey;
                res["provenance"] = Provenance(args);
                return res;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "edit_table",
            Description = "Edit an importable database table and apply it to the model. mode 'merge' updates matching rows on key_fields and appends others; " +
                          "mode 'replace' replaces the whole table. Unlock the model first if locked.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["table_key"] = Str("Database table key"),
                ["rows"] = ArrayOf("object", "List of {field: value} row objects"),
                ["mode"] = Str("merge or replace", ["merge", "replace"], "merge"),
                ["key_fields"] = ArrayOf("string", "Key columns for merge (default: first column)"),
                ["apply"] = Bool("Apply edited tables immediately", true)
            }, ["table_key", "rows"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                com.RequireModelUnlocked("editing database tables");
                var tableKey = RequireStr(args, "table_key");
                var inputRows = new List<Dictionary<string, string>>();
                if (args["rows"] is JsonArray ja)
                {
                    foreach (var item in ja)
                    {
                        if (item is JsonObject jo)
                            inputRows.Add(jo.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? ""));
                    }
                }

                if (inputRows.Count == 0) throw new ArgumentException("Provide at least one row");
                try
                {
                    var outDict = com.Checked("DatabaseTables.GetTableForEditingArray", new Dictionary<string, object?>
                    {
                        ["TableKey"] = tableKey,
                        ["GroupName"] = "All"
                    }).Outputs;

                    var version = Convert.ToInt32(CsiBridgeCom.Pick(outDict, "version") ?? 0);
                    var fields = (CsiBridgeCom.Pick(outDict, "included") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                    var fieldSet = fields.ToHashSet(StringComparer.Ordinal);
                    var current = CsiBridgeCom.RowsFromFlat(
                        fields,
                        CsiBridgeCom.Pick(outDict, "tabledata") as List<object?> ?? [],
                        Convert.ToInt32(CsiBridgeCom.Pick(outDict, "number") ?? 0));

                    var unknown = inputRows.SelectMany(r => r.Keys).Where(k => !fieldSet.Contains(k)).Distinct().OrderBy(x => x).ToList();
                    if (unknown.Count > 0)
                        throw new CsiError($"Unknown fields [{string.Join(", ", unknown)}] for {tableKey}, fields are [{string.Join(", ", fields)}]");

                    var mode = GetStr(args, "mode", "merge");
                    List<Dictionary<string, string>> merged;
                    if (mode == "replace")
                    {
                        merged = inputRows.Select(r => fields.ToDictionary(f => f, f => r.GetValueOrDefault(f, ""))).ToList();
                    }
                    else
                    {
                        var keyFields = GetStrList(args, "key_fields") ?? fields.Take(1).ToList();
                        if (keyFields.Count == 0 || keyFields.Any(k => !fieldSet.Contains(k)) ||
                            inputRows.Any(row => keyFields.Any(k => !row.ContainsKey(k))))
                            throw new ArgumentException("Supply valid key_fields in each merge row");
                        merged = current.Select(r => fields.ToDictionary(f => f, f => r.GetValueOrDefault(f)?.ToString() ?? "")).ToList();
                        var index = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                        foreach (var r in merged)
                            if (!index.TryAdd(string.Join('\u001F', keyFields.Select(k => r.GetValueOrDefault(k, ""))), r))
                                throw new ArgumentException("Ambiguous merge keys. Specify all key_fields.");

                        foreach (var r in inputRows)
                        {
                            var k = string.Join('\u001F', keyFields.Select(kf => r.GetValueOrDefault(kf, "")));
                            if (index.TryGetValue(k, out var hit))
                            {
                                foreach (var kv in r) hit[kv.Key] = kv.Value;
                            }
                            else
                            {
                                var nr = fields.ToDictionary(f => f, f => r.GetValueOrDefault(f, ""));
                                merged.Add(nr);
                                index[k] = nr;
                            }
                        }
                    }

                    var flat = merged.SelectMany(r => fields.Select(f => r.GetValueOrDefault(f, ""))).ToArray();
                    com.Checked("DatabaseTables.SetTableForEditingArray", new object?[] { tableKey, version, fields.ToArray(), merged.Count, flat });

                    if (!GetBool(args, "apply", true))
                        return new Dictionary<string, object?> { ["staged"] = tableKey, ["records"] = merged.Count };

                    var log = com.Checked("DatabaseTables.ApplyEditedTables", new Dictionary<string, object?> { ["FillImportLog"] = true });
                    com.InvalidateMetadataCache();
                    var result = new Dictionary<string, object?>
                    {
                        ["table"] = tableKey,
                        ["records"] = merged.Count,
                        ["ret"] = log.Ret
                    };
                    if (new[] { "NumFatalErrors", "NumErrorMsgs" }.Any(k => Convert.ToInt32(log.Outputs.GetValueOrDefault(k), CultureInfo.InvariantCulture) > 0))
                        throw new CsiError("CSI reported table import errors. Inspect the model and import log.", CsiErrorCode.VERIFICATION_FAILED);
                    foreach (var kv in log.Outputs) result[kv.Key] = kv.Value;
                    return result;
                }
                catch
                {
                    try { com.Invoke("DatabaseTables.CancelTableEditing"); } catch { }
                    throw;
                }
            })
        });

        // 6. Results & Bridge Superstructure/Substructure Results
        server.AddTool(new McpToolDef
        {
            Name = "get_results",
            Toolset = "results",
            ReadOnly = true,
            Idempotent = true,
            Description = $"Analysis results via the Results API, one row per result. Omit cases and combos to keep the current output selection. Aliases: {string.Join(", ", resultAliases.Keys)}.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["function"] = Str("Results function name or alias"),
                ["name"] = Str("Object/Element/Group name", null, "All"),
                ["item_type"] = Str("Selection scope", ["Object", "Element", "Group", "Selection"], "Group"),
                ["cases"] = ArrayOf("string", "Load cases to select for output"),
                ["combos"] = ArrayOf("string", "Load combinations to select for output"),
                ["cursor"] = Int("Zero-based row offset instead of CSV"),
                ["max_rows"] = Int("Max inline rows before writing CSV", 500),
                ["csv_path"] = Str("Optional explicit CSV output path"),
                ["use_cache"] = Bool("Allow reuse in verified hidden sessions. See cache in the response.", true)
            }, ["function"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var fnInput = RequireStr(args, "function");
                var fn = resultAliases.GetValueOrDefault(fnInput, fnInput);
                if (fn.Contains('.') || Capabilities.Lookup(prod.Namespace, "cAnalysisResults", com.FindMethod($"Results.{fn}").Method.Name) != Access.Read)
                    throw new CsiError("Unknown results method", CsiErrorCode.API_UNSUPPORTED);
                var selectedCases = GetStrList(args, "cases");
                var selectedCombos = GetStrList(args, "combos");
                var lookup = com.FindMethod($"Results.{fn}");
                var paramNames = lookup.Method.GetParameters().Select(p => p.Name!.ToLowerInvariant()).ToHashSet();
                var callArgs = new Dictionary<string, object?>();
                if (paramNames.Contains("name"))
                    callArgs["Name"] = GetStr(args, "name", "All");
                if (paramNames.Contains("itemtypeelm"))
                    callArgs["ItemTypeElm"] = ItemTypes[GetStr(args, "item_type", "Group")];

                var outDict = ResultCache.Read(com, fn, GetStr(args, "name", "All"), GetStr(args, "item_type", "Group"),
                    selectedCases, selectedCombos, GetBool(args, "use_cache", true), () =>
                    {
                        using var outputSelection = OutputSelection.Use(com, selectedCases, selectedCombos);
                        return com.Checked($"Results.{fn}", callArgs).Outputs;
                    }, out var cacheInfo);
                var rows = CsiBridgeCom.ViewFromColumns(outDict, CsiBridgeCom.CountKey(outDict));
                var limit = GetInt(args, "max_rows", 500);
                var offset = GetIntOpt(args, "cursor");
                var res = offset.HasValue ? Page(rows, offset.Value, limit) : LimitRows(rows, limit, GetStrOpt(args, "csv_path"), fn);
                res["function"] = fn;
                res["cache"] = cacheInfo;
                res["provenance"] = Provenance(args);
                return res;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "modal_summary",
            Toolset = "results",
            ReadOnly = true,
            Idempotent = true,
            Description = "Per modal case: first mode period (s), frequency (Hz), mode count and final cumulative participating mass fractions along global X/Y/Z. Uses the current output selection if cases are omitted.",
            InputSchema = SchemaBuilder.Object(new() { ["cases"] = ArrayOf("string", "Modal cases to select") }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                using var outputSelection = OutputSelection.Use(com, GetStrList(args, "cases"), null);
                var data = com.Checked("Results.ModalParticipatingMassRatios").Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(data, CsiBridgeCom.CountKey(data));
                var summaries = rows.GroupBy(r => (string)r["LoadCase"]!).Select(group =>
                {
                    var modes = group.OrderBy(r => Convert.ToDouble(r["StepNum"], CultureInfo.InvariantCulture)).ToArray();
                    var period = Convert.ToDouble(modes[0]["Period"], CultureInfo.InvariantCulture);
                    var last = new Dictionary<string, object?>(modes[^1], StringComparer.OrdinalIgnoreCase);
                    return new
                    {
                        name = group.Key, modes = modes.Length, first_period_s = period,
                        first_frequency_hz = period > 0 ? 1 / period : (double?)null,
                        sum_ux = last["SumUX"], sum_uy = last["SumUY"], sum_uz = last["SumUZ"]
                    };
                }).ToArray();
                return new { cases = summaries, provenance = Provenance(args) };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "summarize_results",
            Toolset = "results",
            ReadOnly = true,
            Idempotent = true,
            Description = "Compute compact governing envelope (min, max, abs_max + controlling row) across all numeric columns of a Results function in one low-token call.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["function"] = Str("Results function name or alias (e.g. frame_force, base_react, joint_displ, story_drifts)"),
                ["name"] = Str("Object/Element/Group name", null, "All"),
                ["item_type"] = Str("Selection scope", ["Object", "Element", "Group", "Selection"], "Group"),
                ["cases"] = ArrayOf("string", "Load cases to select for output"),
                ["combos"] = ArrayOf("string", "Load combinations to select for output")
            }, ["function"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var fnInput = RequireStr(args, "function");
                var fn = resultAliases.GetValueOrDefault(fnInput, fnInput);
                if (fn.Contains('.') || Capabilities.Lookup(prod.Namespace, "cAnalysisResults", com.FindMethod($"Results.{fn}").Method.Name) != Access.Read)
                    throw new CsiError("Unknown results method", CsiErrorCode.API_UNSUPPORTED);
                using var outputSelection = OutputSelection.Use(com, GetStrList(args, "cases"), GetStrList(args, "combos"));

                var lookup = com.FindMethod($"Results.{fn}");
                var paramNames = lookup.Method.GetParameters().Select(p => p.Name!.ToLowerInvariant()).ToHashSet();
                var callArgs = new Dictionary<string, object?>();
                if (paramNames.Contains("name")) callArgs["Name"] = GetStr(args, "name", "All");
                if (paramNames.Contains("itemtypeelm")) callArgs["ItemTypeElm"] = ItemTypes[GetStr(args, "item_type", "Group")];

                var outDict = com.Checked($"Results.{fn}", callArgs).Outputs;
                var rows = CsiBridgeCom.RowsFromColumns(outDict, CsiBridgeCom.CountKey(outDict));
                var envelope = new Dictionary<string, object?>();

                if (rows.Count > 0)
                {
                    foreach (var col in rows[0].Keys)
                    {
                        double minV = double.PositiveInfinity, maxV = double.NegativeInfinity, absMaxV = -1;
                        Dictionary<string, object?>? minRow = null, maxRow = null, absRow = null;
                        int numericCount = 0;
                        foreach (var r in rows)
                        {
                            if (r[col] is double or float or int or long)
                            {
                                double v = Convert.ToDouble(r[col], CultureInfo.InvariantCulture);
                                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                                numericCount++;
                                if (v < minV) { minV = v; minRow = r; }
                                if (v > maxV) { maxV = v; maxRow = r; }
                                if (Math.Abs(v) > absMaxV) { absMaxV = Math.Abs(v); absRow = r; }
                            }
                        }
                        if (numericCount > 0)
                        {
                            envelope[col] = new Dictionary<string, object?>
                            {
                                ["min"] = minV,
                                ["min_row"] = minRow,
                                ["max"] = maxV,
                                ["max_row"] = maxRow,
                                ["abs_max"] = absMaxV,
                                ["abs_max_row"] = absRow,
                                ["abs_max_case"] = absRow?.GetValueOrDefault("LoadCase") ?? absRow?.GetValueOrDefault("OutputCase"),
                                ["abs_max_obj"] = absRow?.GetValueOrDefault("Obj") ?? absRow?.GetValueOrDefault("Elm") ?? absRow?.GetValueOrDefault("Story")
                            };
                        }
                    }
                }

                return new Dictionary<string, object?>
                {
                    ["function"] = fn,
                    ["rows_scanned"] = rows.Count,
                    ["envelope"] = envelope,
                    ["provenance"] = Provenance(args)
                };
            })
        });

        if (prod.IsBridge || unified)
        server.AddTool(new McpToolDef
        {
            Name = "get_bridge_super_cut_results",
            Toolset = "results",
            ReadOnly = true,
            Idempotent = true,
            Description = "Bridge superstructure cut results: 'locations' lists cut count/locations via BridgeAdvancedSuper, " +
                          "'forces' calls Results.BridgeSuperCutForces, 'longit_stress' calls Results.BridgeSuperCutLongitStress, " +
                          "'princ_stress_web' calls Results.BridgeSuperCutPrincStressWeb.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["bridge_name"] = Str("Bridge object name"),
                ["kind"] = Str("Result kind", ["locations", "forces", "longit_stress", "princ_stress_web"], "forces"),
                ["cut_index"] = Int("Superstructure cut index (1-based; omit to query cut 1)", 1),
                ["point_index"] = Int("Stress point index (for longit_stress / princ_stress_web)", 1),
                ["response_type"] = Int("ResponseType for BridgeSuperCutForces (0 = Entire Section, 1 = Girder, etc.)", 0),
                ["cases"] = ArrayOf("string", "Load cases to select for output"),
                ["combos"] = ArrayOf("string", "Load combinations to select for output"),
                ["cursor"] = Int("Zero-based row offset instead of CSV"),
                ["max_rows"] = Int("Max inline rows before writing CSV", 500),
                ["csv_path"] = Str("Optional explicit CSV output path")
            }, ["bridge_name"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var bridge = RequireStr(args, "bridge_name");
                var kind = GetStr(args, "kind", "forces");

                if (kind == "locations")
                {
                    var countOut = com.Checked("BridgeAdvancedSuper.CountSuperCut", new Dictionary<string, object?> { ["Name"] = bridge }).Outputs;
                    int count = Convert.ToInt32(countOut.Values.FirstOrDefault() ?? 0, CultureInfo.InvariantCulture);
                    var cuts = new List<Dictionary<string, object?>>();
                    for (int i = 1; i <= count; i++)
                    {
                        var loc = com.Invoke("BridgeAdvancedSuper.GetSuperCutLocation", new Dictionary<string, object?>
                        {
                            ["Name"] = bridge,
                            ["CutIndex"] = i
                        }).Outputs;
                        loc["CutIndex"] = i;
                        cuts.Add(loc);
                    }
                    return new Dictionary<string, object?> { ["provenance"] = Provenance(args), ["bridge_name"] = bridge, ["cut_count"] = count, ["cuts"] = cuts };
                }

                using var outputSelection = OutputSelection.Use(com, GetStrList(args, "cases"), GetStrList(args, "combos"));
                int cutIdx = GetInt(args, "cut_index", 1);

                InvokeResult inv = kind switch
                {
                    "forces" => com.Checked("Results.BridgeSuperCutForces", new Dictionary<string, object?>
                    {
                        ["Name"] = bridge,
                        ["CutIndex"] = cutIdx,
                        ["ResultF1"] = true, ["ResultF2"] = true, ["ResultF3"] = true,
                        ["ResultM1"] = true, ["ResultM2"] = true, ["ResultM3"] = true,
                        ["ResponseType"] = GetInt(args, "response_type", 0)
                    }),
                    "longit_stress" => com.Checked("Results.BridgeSuperCutLongitStress", new Dictionary<string, object?>
                    {
                        ["Name"] = bridge,
                        ["CutIndex"] = cutIdx,
                        ["PointIndex"] = GetInt(args, "point_index", 1)
                    }),
                    "princ_stress_web" => com.Checked("Results.BridgeSuperCutPrincStressWeb", new Dictionary<string, object?>
                    {
                        ["Name"] = bridge,
                        ["CutIndex"] = cutIdx,
                        ["PointIndex"] = GetInt(args, "point_index", 1)
                    }),
                    _ => throw new CsiError($"Unknown kind {kind}")
                };

                var rows = CsiBridgeCom.ViewFromColumns(inv.Outputs, CsiBridgeCom.CountKey(inv.Outputs));
                var limit = GetInt(args, "max_rows", 500);
                var res = GetIntOpt(args, "cursor") is int offset ? Page(rows, offset, limit)
                    : LimitRows(rows, limit, GetStrOpt(args, "csv_path"), $"bridge_super_{kind}");
                res["bridge_name"] = bridge;
                res["kind"] = kind;
                res["cut_index"] = cutIdx;
                res["provenance"] = Provenance(args);
                return res;
            })
        });

        if (prod.IsBridge || unified)
        server.AddTool(new McpToolDef
        {
            Name = "get_bridge_substructure_results",
            Toolset = "results",
            ReadOnly = true,
            Idempotent = true,
            Description = "Query bridge substructure design request bents and column stations/forces via BridgeAdvancedSubstr.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["request_name"] = Str("Bridge substructure design request name"),
                ["range_index"] = Int("Optional bent/range index (1-based) to query column stations")
            }, ["request_name"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var req = RequireStr(args, "request_name");
                var bents = com.Invoke("BridgeAdvancedSubstr.GetRequestedBents", new Dictionary<string, object?> { ["ReqName"] = req }).Outputs;
                var result = new Dictionary<string, object?> { ["provenance"] = Provenance(args), ["request_name"] = req, ["bents"] = bents };
                var rangeIdx = GetIntOpt(args, "range_index");
                if (rangeIdx.HasValue)
                {
                    result["column_stations"] = com.Invoke("BridgeAdvancedSubstr.GetRequestedColumnStations", new Dictionary<string, object?>
                    {
                        ["ReqName"] = req,
                        ["RangeIndex"] = rangeIdx.Value
                    }).Outputs;
                }
                return result;
            })
        });

        // 7. Generic Whole-API & Docs
        server.AddTool(new McpToolDef
        {
            Name = "call_api",
            Description = "Invoke a classified method. Inspect first with inspect_api. File and lifecycle methods use dedicated tools.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["path"] = Str("Dotted path under SapModel"),
                ["args"] = Any("Named object {param: value} or positional array"),
                ["confirm_destructive"] = Bool("Required true when calling Delete*/Remove*/Clear* methods", false)
            }, ["path"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var path = RequireStr(args, "path");
                var lookup = com.FindMethod(path);
                var role = Capabilities.Lookup(prod.Namespace, lookup.InterfaceName, lookup.Method.Name);
                if (role == Access.Managed) throw new CsiError("Unclassified or restricted method", CsiErrorCode.PERMISSION_DENIED);
                var res = com.Invoke(string.Join(".", lookup.CanonicalParts), args["args"]);
                if (lookup.InterfaceName == "cAnalysisResults")
                    CsiBridgeCom.RowsFromColumns(res.Outputs, CsiBridgeCom.CountKey(res.Outputs));
                bool returnsValue = lookup.Method.Name.StartsWith("Count") || lookup.Method.ReturnType != typeof(int);
                if (!returnsValue && res.Ret is int code && code != 0)
                    throw new CsiError($"API returned {code}", CsiErrorCode.VERIFICATION_FAILED);
                return new Dictionary<string, object?>
                {
                    ["permission"] = role.ToString(),
                    ["provenance"] = role == Access.Read ? Provenance(args) : null,
                    ["function"] = res.Function,
                    ["ret"] = res.Ret,
                    ["ok"] = true,
                    ["outputs"] = res.Outputs
                };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "search_api",
            Toolset = "docs",
            ReadOnly = true,
            Idempotent = true,
            Description = "Search both CSiBridge API help files (CSI_OAPI_Documentation.chm and CSI_OAPI_Bridge_Modeler.chm) by keywords.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["query"] = Str("Search keywords"),
                ["limit"] = Int("Maximum results", 20)
            }, ["query"]),
            Handler = async args =>
            {
                var q = RequireStr(args, "query");
                var limit = GetInt(args, "limit", 20);
                var classMap = await com.Sta.RunAsync(() => com.ClassPaths());
                var activeDocs = docs.ForProduct(com.InstallDir, com.ProductCfg);
                var hits = await Task.Run(() => activeDocs.Search(q, limit, classMap));
                return new Dictionary<string, object?> { ["query"] = q, ["count"] = hits.Count, ["results"] = hits };
            }
        });

        server.AddTool(new McpToolDef
        {
            Name = "api_doc",
            Toolset = "docs",
            ReadOnly = true,
            Idempotent = true,
            Description = "Documentation of one CSiBridge API function (dotted path) plus live .NET reflection parameters, directions, defaults, and enum values.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["path"] = Str("Dotted path like 'BridgeModeler_1.BridgeObject.Update' or 'FrameObj.AddByCoord'"),
                ["include_example"] = Bool("Include VBA/C# code example from help", false)
            }, ["path"]),
            Handler = async args =>
            {
                var path = RequireStr(args, "path");
                string? iface = null;
                object typelib;
                try
                {
                    var lookup = await com.Sta.RunAsync(() => com.FindMethod(path));
                    iface = lookup.InterfaceName;
                    path = string.Join('.', lookup.CanonicalParts);
                    typelib = CsiBridgeCom.Describe(lookup.Method);
                }
                catch (Exception ex)
                {
                    typelib = $"not resolved: {ex.Message}";
                }

                var activeDocs = docs.ForProduct(com.InstallDir, com.ProductCfg);
                var entry = await Task.Run(() => activeDocs.Lookup(path, iface));
                var doc = new Dictionary<string, object?>
                {
                    ["path"] = path,
                    ["typelib_parameters"] = typelib
                };
                if (entry is not null)
                {
                    doc["signature"] = entry.Signature;
                    doc["parameters"] = entry.Parameters;
                    if (!string.IsNullOrEmpty(entry.Returns)) doc["returns"] = entry.Returns;
                    doc["remarks"] = entry.Remarks;
                    if (!string.IsNullOrEmpty(entry.ReleaseNotes)) doc["release_notes"] = entry.ReleaseNotes;
                    if (GetBool(args, "include_example", false)) doc["example"] = entry.Example;
                }
                else
                {
                    doc["note"] = "No help topic found";
                }
                return doc;
            }
        });

        server.AddTool(new McpToolDef
        {
            Name = "list_manuals",
            Toolset = "docs",
            ReadOnly = true,
            Idempotent = true,
            Description = "List the local CSiBridge PDF manuals installed under Manuals\\BridgeDocs.xml (filterable by keyword, e.g. 'seismic', 'wind', 'rating', 'AASHTO', 'Eurocode', 'segmental').",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["contains"] = Str("Optional keyword filter")
            }),
            Handler = args => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["manuals"] = docs.ForProduct(com.InstallDir, com.ProductCfg).ListManuals(GetStrOpt(args, "contains"))
            })
        });
    }

    internal static Dictionary<string, object?> Page(IReadOnlyList<Dictionary<string, object?>> rows, int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 10000) throw new ArgumentException("Invalid page");
        var page = Enumerable.Range(offset, Math.Min(limit, Math.Max(0, rows.Count-offset))).Select(i=>rows[i]).ToList();
        bool more = offset + page.Count < rows.Count;
        return new() { ["rows"] = page, ["cursor"] = offset, ["total_rows"] = rows.Count,
            ["returned_rows"] = page.Count, ["truncated"] = more, ["next_cursor"] = more ? offset + page.Count : null };
    }

    private static List<string> SafeNameList(CsiBridgeCom com, string path)
    {
        try
        {
            var outDict = com.Invoke(path).Outputs;
            foreach (var v in outDict.Values)
            {
                if (v is List<object?> list)
                    return list.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList();
            }
        }
        catch { }
        return [];
    }

    private static string? SafeCode(CsiBridgeCom com, string path)
    {
        try
        {
            var outDict = com.Invoke(path).Outputs;
            return outDict.Values.OfType<string>().FirstOrDefault();
        }
        catch { return null; }
    }

    internal static List<Dictionary<string, object?>> ApplyRowFilterAndSort(
        List<Dictionary<string, object?>> rows,
        JsonObject? filter,
        string? sortBy,
        bool descending)
    {
        if (rows.Count > 0)
        {
            var columns = rows[0].Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(sortBy) && !columns.Contains(sortBy))
                throw new ArgumentException("Unknown sort column: " + sortBy);
            if (filter != null && filter.Any(pair => !columns.Contains(pair.Key)))
                throw new ArgumentException("Unknown filter column");
        }
        IEnumerable<Dictionary<string, object?>> seq = rows;

        if (filter is not null && filter.Count > 0)
        {
            seq = seq.Where(row =>
            {
                foreach (var kv in filter)
                {
                    var expected = kv.Value?.ToString() ?? "";
                    var actual = row.FirstOrDefault(r => r.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)).Value?.ToString() ?? "";
                    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            });
        }

        var list = seq.ToList();
        if (!string.IsNullOrWhiteSpace(sortBy))
        {
            list.Sort((a, b) =>
            {
                var sa = a.FirstOrDefault(r => r.Key.Equals(sortBy, StringComparison.OrdinalIgnoreCase)).Value?.ToString() ?? "";
                var sb = b.FirstOrDefault(r => r.Key.Equals(sortBy, StringComparison.OrdinalIgnoreCase)).Value?.ToString() ?? "";
                bool na = TryNumber(sa, out double da), nb = TryNumber(sb, out double db);
                int cmp = na && nb ? da.CompareTo(db) : na != nb ? (na ? -1 : 1)
                    : string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
                return descending ? -cmp : cmp;
            });
        }

        return list;
    }

    internal static bool TryNumber(string s, out double value) =>
        double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    internal static string CsvEscape(string s)
    {
        if (s.TrimStart() is [var first, ..] && first is '=' or '+' or '-' or '@' && !TryNumber(s, out _))
            s = "'" + s;
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static string RequireStr(JsonObject args, string key) =>
        args[key]?.GetValue<string>() ?? throw new ArgumentException($"Missing required parameter '{key}'");

    private static string GetStr(JsonObject args, string key, string fallback) =>
        args[key]?.GetValue<string>() ?? fallback;

    private static string? GetStrOpt(JsonObject args, string key) =>
        args[key]?.GetValue<string>();

    private static bool GetBool(JsonObject args, string key, bool fallback) =>
        args[key]?.GetValue<bool>() ?? fallback;

    private static int GetInt(JsonObject args, string key, int fallback) =>
        args[key]?.GetValue<int>() ?? fallback;

    private static int? GetIntOpt(JsonObject args, string key) =>
        args[key] is JsonValue jv && jv.TryGetValue<int>(out var v) ? v : null;

    private static double GetNum(JsonObject args, string key, double fallback) =>
        args[key]?.GetValue<double>() ?? fallback;

    private static List<string>? GetStrList(JsonObject args, string key)
    {
        if (args[key] is not JsonArray ja) return null;
        return ja.Select(x => x?.GetValue<string>() ?? "").ToList();
    }
}
