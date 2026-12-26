using System.Globalization;
using System.Text.Json.Nodes;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

/// <summary>
/// rvt-mcp-inspired governance, targeting, checkpointing, auditing, batching,
/// ToolBaker, reporting tools, and built-in MCP workflow prompts.
/// </summary>
public static class RvtStyleTools
{
    public static void RegisterAll(McpServer server, CsiBridgeCom com, CsiDocs docs, TargetSafety safety, ToolBaker baker)
    {
        server.Service = new Engineering(server, com, safety);
        Verification.Register(server, com);
        var updater = new UpdateChecker(Program.AppVersion);

        // --- Meta & Multi-Instance Target Pinning ---
        server.AddTool(new McpToolDef
        {
            Name = "health",
            Toolset = "meta",
            ReadOnly = true,
            Idempotent = true,
            Description = "Comprehensive gateway health check: server version, product (CSiBridge/SAP2000/ETABS), mode, install/OAPI version, " +
                          "running CSI instances, active connection & target pin, and optional GitHub release update check (check_updates=true).",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["detail"] = Str("Summary bypasses the STA for watchdog checks", ["summary", "full"], "full"),
                ["check_updates"] = Bool("Check GitHub Releases for a newer version of csix-mcp (read-only, cached 12h)", false)
            }),
            Handler = async args =>
            {
                var diagnostics = new { utc = DateTimeOffset.UtcNow, operation = server.State,
                    queue_length = com.Sta.QueueLength, busy_ms = com.Sta.BusyMilliseconds,
                    last_api_success = com.LastSuccess, working_set_bytes = Environment.WorkingSet,
                    max_risk = server.Options.MaxRisk, product = com.ProductCfg.Key, transport = com.TransportMode };
                if ((string?)args["detail"] == "summary") return diagnostics;
                var checkUpdates = GetBool(args, "check_updates", false);
                var updateInfo = checkUpdates ? await updater.CheckAsync() : updater.NotChecked();
                return await com.Sta.RunAsync<object?>(() =>
                {
                    var status = com.Status();
                    var running = TargetSafety.ListAvailableTargets();
                    return new Dictionary<string, object?>
                    {
                        ["ok"] = true,
                        ["gateway"] = diagnostics,
                        ["server"] = $"csix-{com.ProductCfg.Key} v{Program.AppVersion} (C# / .NET 10)",
                        ["product"] = com.Product,
                        ["read_only_mode"] = server.Options.ReadOnlyMode,
                        ["tools_registered"] = server.Tools.Count,
                        ["prompts_registered"] = server.Prompts.Count,
                        ["max_response_chars"] = server.Options.MaxResponseChars,
                        ["running_csi_instances"] = running.Count,
                        ["target_pin"] = safety.GetCurrentTarget(com),
                        ["update"] = updateInfo,
                        ["status"] = status
                    };
                });
            }
        });

        server.AddTool(new McpToolDef
        {
            Name = "list_available_targets",
            Toolset = "meta",
            ReadOnly = true,
            Idempotent = true,
            Description = "List running CSI Windows instances (CSiBridge, SAP2000, ETABS) with target_id, PID, window title, start time, and executable path.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["targets"] = TargetSafety.ListAvailableTargets()
            })
        });

        var switchProps = new Dictionary<string, JsonObject>
        {
            ["pid"] = Int($"Target {(com.UnifiedMode ? "CSI" : com.Product)} process ID (omit to attach to active instance)"),
            ["expected_model"] = Str($"Optional expected full {(com.UnifiedMode ? "model" : com.FileExt)} path; fails if active model differs"),
            ["verify"] = Bool("False restricts the target to inspection until verified with switch_target", true),
            ["rebind"] = Bool("Explicitly accept switching from an already-pinned instance or model", false)
        };
        if (com.UnifiedMode)
            switchProps["product"] = Str("Optional CSI product (auto-detected from PID if omitted)", ["csibridge", "sap2000", "etabs"]);
        server.AddTool(new McpToolDef
        {
            Name = "switch_target",
            Toolset = "meta",
            ReadOnly = true,
            Description = $"Bind this MCP server to a specific running {(com.UnifiedMode ? "CSI" : com.Product)} instance by PID and pin its active model path. " +
                          "Changing from an already-pinned instance or model requires rebind=true.",
            InputSchema = SchemaBuilder.Object(switchProps),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var pid = GetIntOpt(args, "pid");
                var rebind = GetBool(args, "rebind", false);
                if (com.UnifiedMode)
                {
                    ProductConfig? wanted = GetStrOpt(args, "product") is string pName ? ProductConfig.Resolve(pName) : null;
                    if (wanted is null && pid.HasValue)
                    {
                        var match = TargetSafety.ListAvailableTargets().FirstOrDefault(t => t.GetValueOrDefault("pid") is int id && id == pid.Value);
                        if (match?.GetValueOrDefault("product")?.ToString() is string disp) wanted = ProductConfig.Resolve(disp);
                    }
                    if (wanted is not null) com.SwitchProduct(wanted, disconnectIfConnected: rebind);
                }
                return safety.SwitchTarget(
                    com,
                    pid,
                    GetStrOpt(args, "expected_model"),
                    GetBool(args, "verify", true),
                    rebind);
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "get_current_target",
            Toolset = "meta",
            ReadOnly = true,
            Idempotent = true,
            Description = $"Inspect the current pinned {com.Product} PID, pinned model path, active model path, and whether the pin still matches.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() => safety.GetCurrentTarget(com))
        });

        // --- Local Checkpoints ---
        server.AddTool(new McpToolDef
        {
            Name = "save_checkpoint",
            Toolset = "checkpoints",
            ReadOnly = false,
            Description = $"Save a timestamped local {com.FileExt} checkpoint snapshot of the active {com.Product} model before major edits.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["label"] = Str("Short checkpoint label (e.g. 'before-girder-resize')", null, "checkpoint"),
                ["save_current_first"] = Bool("Save the active model to disk before copying checkpoint", true)
            }),
            Handler = args => com.Sta.RunAsync<object?>(() => safety.SaveCheckpoint(
                com,
                GetStr(args, "label", "checkpoint"),
                GetBool(args, "save_current_first", true)))
        });

        server.AddTool(new McpToolDef
        {
            Name = "manage_checkpoints",
            Toolset = "checkpoints",
            ReadOnly = false,
            Description = $"List, restore, delete, or prune local {com.FileExt} checkpoints for the active {com.Product} model.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["action"] = Str("Checkpoint action", ["list", "restore", "delete", "prune"], "list"),
                ["checkpoint_id"] = Str("Checkpoint ID (required for restore/delete)"),
                ["keep_latest"] = Int("Number of newest checkpoints to keep when action='prune'", 5)
            }, ["action"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var action = RequireStr(args, "action");
                var target = com.Status();
                var modelFile = target.GetValueOrDefault("model_file")?.ToString();
                if (action != "list") safety.RequireWriteTarget(modelFile, target.GetValueOrDefault("pid") as int?);
                if (action != "list" && string.IsNullOrWhiteSpace(modelFile))
                    throw new CsiError("Select a saved model first", CsiErrorCode.MODEL_CHANGED);

                if (action == "list")
                    return new Dictionary<string, object?> { ["checkpoints"] = safety.ListCheckpoints(modelFile) };

                if (action == "restore")
                    return safety.RestoreCheckpoint(com, RequireStr(args, "checkpoint_id"), modelFile);

                if (action == "delete")
                {
                    var id = RequireStr(args, "checkpoint_id");
                    return new Dictionary<string, object?> { ["deleted"] = safety.DeleteCheckpoint(id, modelFile), ["checkpoint_id"] = id };
                }

                if (action == "prune")
                {
                    int keep = Math.Max(0, GetInt(args, "keep_latest", 5));
                    var all = safety.ListCheckpoints(modelFile);
                    int removed = 0;
                    foreach (var cp in all.Skip(keep))
                        if (safety.DeleteCheckpoint(cp.Id, modelFile)) removed++;
                    return new Dictionary<string, object?> { ["removed"] = removed, ["remaining"] = Math.Min(all.Count, keep) };
                }

                throw new CsiError($"Unknown checkpoint action '{action}'");
            })
        });

        // --- Model Audit, Preflight, Bulk Context, Impact Survey & Change Ledger ---
        server.AddTool(new McpToolDef
        {
            Name = "preflight_check",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = "Structured preflight validation before editing or analyzing a bridge model: checks connection, units, lock state, pending bridge updates, saved file, load definitions, and analysis status.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["intent"] = Str("Intended operation type", ["edit", "analysis", "results"], "edit")
            }),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var intent = GetStr(args, "intent", "edit");
                var st = com.Status();
                bool connected = st["connected"] is true;
                var warnings = new List<string>();
                if (!connected)
                {
                    return new Dictionary<string, object?>
                    {
                        ["intent"] = intent,
                        ["can_proceed"] = false,
                        ["preflight"] = new Dictionary<string, object?> { ["model_connected"] = false },
                        ["warnings"] = new[] { $"Not connected to {com.Product}. Call connect() first." }
                    };
                }

                bool locked = st["model_locked"] is true;
                var modelFile = st.GetValueOrDefault("model_file")?.ToString();
                var units = st.GetValueOrDefault("present_units")?.ToString();
                var pending = com.ProductCfg.IsBridge ? Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges") : [];
                var designCodes = new Dictionary<string, string?>();
                var codePaths = com.ProductCfg.IsBridge
                    ? new[] { "BridgeDesign.GetCodeSuper", "BridgeDesign.GetCodeSubStructure", "BridgeDesign.GetCodeRating", "BridgeDesign.GetCodeSeismic" }
                    : com.ProductCfg.DesignKinds.Values.Select(x => x.Obj + ".GetCode");
                foreach (var path in codePaths)
                {
                    try { designCodes[path] = com.Checked(path).Outputs.Values.OfType<string>().FirstOrDefault(); }
                    catch when (!StaExecutor.Token.IsCancellationRequested) { designCodes[path] = null; }
                }
                var patterns = Engineering.Names(com, "LoadPatterns.GetNameList");
                var combos = Engineering.Names(com, "RespCombo.GetNameList");
                var statusOut = com.Checked("Analyze.GetCaseStatus").Outputs;
                var cCodes = Verification.Cases(statusOut).Values;
                bool anyFinished = cCodes.Any(c => c == 4);
                bool anyFailed = cCodes.Any(c => c is 2 or 3);

                bool targetReady = safety.Pin.VerifiedAtUtc == null || safety.Pin.VerifiedForWrite &&
                    safety.MatchesPin(modelFile, st.GetValueOrDefault("pid") as int?);
                if (!targetReady && intent != "results") warnings.Add("Verify the active model and PID using switch_target.");
                if (intent == "edit" && locked) warnings.Add("Model is locked; call set_model_locked(locked=false) before editing.");
                if (intent == "analysis" && !File.Exists(modelFile)) warnings.Add("Model must be saved to a model file before running analysis.");
                if (intent == "analysis" && pending.Count > 0) warnings.Add($"Bridge object(s) have pending updates: [{string.Join(", ", pending)}]. Run update_bridge_object first.");
                if (string.IsNullOrEmpty(units)) warnings.Add("Cannot determine the current units.");
                if (intent == "analysis" && cCodes.Count == 0) warnings.Add("No analysis cases available.");
                if (intent == "results" && pending.Count > 0) warnings.Add("Bridge updates are pending. Recheck the linked model before reviewing results.");
                if (intent == "results" && !anyFinished) warnings.Add("No load cases have finished analysis yet.");
                if (anyFailed) warnings.Add("One or more load cases failed or did not finish.");

                bool canProceed = intent switch
                {
                    "edit" => !locked,
                    "analysis" => File.Exists(modelFile) && pending.Count == 0 && cCodes.Count > 0,
                    "results" => anyFinished && pending.Count == 0,
                    _ => true
                };

                canProceed &= !string.IsNullOrEmpty(units) && (intent == "results" ? !anyFailed : targetReady);
                return new Dictionary<string, object?>
                {
                    ["intent"] = intent,
                    ["can_proceed"] = canProceed,
                    ["preflight"] = new Dictionary<string, object?>
                    {
                        ["model_connected"] = true,
                        ["model_file"] = modelFile,
                        ["model_revision"] = com.ModelRevision,
                        ["write_target_allowed"] = targetReady,
                        ["units_verified"] = !string.IsNullOrEmpty(units),
                        ["present_units"] = units,
                        ["model_locked"] = locked,
                        ["pending_updates"] = pending.Count > 0,
                        ["pending_bridge_objects"] = pending,
                        ["load_patterns"] = patterns,
                        ["load_combos"] = combos,
                        ["case_count"] = cCodes.Count,
                        ["design_codes"] = designCodes,
                        ["solver_warnings_checked"] = false,
                        ["bridge_objects"] = com.ProductCfg.IsBridge ? Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetNameList") : null,
                        ["load_definitions_valid"] = null,
                        ["analysis_current"] = com.AnalyzedRevision == com.ModelRevision && anyFinished && !anyFailed && pending.Count == 0
                    },
                    ["warnings"] = warnings
                };
            })
        });

        if (com.ProductCfg.IsBridge)
        server.AddTool(new McpToolDef
        {
            Name = "get_bridge_context",
            Toolset = "bridge",
            ReadOnly = true,
            Idempotent = true,
            Description = "Unified bulk context call returning model status, provenance, bridge objects, layout lines, deck sections, lanes, load patterns, load cases, design codes, and pending-update warnings in one round-trip.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                var st = com.Status();
                if (st["connected"] is not true)
                    throw new CsiError($"Not connected to {com.Product} : call connect first", CsiErrorCode.CONNECTION_LOST);

                var statusOut = com.Checked("Analyze.GetCaseStatus").Outputs;
                Verification.Cases(statusOut);
                var cNames = (CsiBridgeCom.Pick(statusOut, "name") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                var cCodes = (CsiBridgeCom.Pick(statusOut, "status") as List<object?>)?.Select(x => Convert.ToInt32(x ?? 0, CultureInfo.InvariantCulture)).ToList() ?? [];
                var pending = com.ProductCfg.IsBridge ? Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges") : [];

                string? SafeCode(string path)
                {
                    try { return com.Invoke(path).Outputs.Values.OfType<string>().FirstOrDefault(); }
                    catch { return null; }
                }

                return new Dictionary<string, object?>
                {
                    ["provenance"] = com.BuildProvenance(),
                    ["bridge_objects"] = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetNameList"),
                    ["pending_bridge_updates"] = pending,
                    ["layout_lines"] = SafeNameList(com, "BridgeModeler_1.LayoutLine.GetNameList"),
                    ["deck_sections"] = SafeNameList(com, "BridgeModeler_1.DeckSection.GetNameList"),
                    ["lanes"] = SafeNameList(com, "BridgeModeler_1.Lane.GetNameList"),
                    ["load_patterns"] = SafeNameList(com, "LoadPatterns.GetNameList"),
                    ["load_cases"] = new Dictionary<string, object?>
                    {
                        ["total"] = cNames.Count,
                        ["finished"] = cCodes.Count(c => c == 4),
                        ["not_run"] = cCodes.Count(c => c == 1),
                        ["failed"] = cCodes.Count(c => c is 2 or 3),
                        ["names"] = cNames
                    },
                    ["load_combos"] = SafeNameList(com, "RespCombo.GetNameList"),
                    ["design_codes"] = new Dictionary<string, object?>
                    {
                        ["superstructure"] = SafeCode("BridgeDesign.GetCodeSuper"),
                        ["substructure"] = SafeCode("BridgeDesign.GetCodeSubStructure"),
                        ["rating"] = SafeCode("BridgeDesign.GetCodeRating"),
                        ["seismic"] = SafeCode("BridgeDesign.GetCodeSeismic")
                    }
                };
            })
        });

        // --- Before-and-After Model State Diff ---
        Dictionary<string, object?>? lastSnapshot = null;

        Dictionary<string, object?> CaptureModelSnapshot()
        {
            var st = com.Status();
            if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
            int Count(string path) => com.Invoke(path).Ret is int n && n >= 0 ? n :
                throw new CsiError("Invalid object count", CsiErrorCode.VERIFICATION_FAILED);
            List<string> BridgeNames(string path) => com.ProductCfg.IsBridge ?
                Engineering.Names(com, "BridgeModeler_1." + path) : [];
            var snapshot = new Dictionary<string, object?>
            {
                ["captured_at_utc"] = DateTimeOffset.UtcNow.ToString("O"),
                ["model_revision"] = com.ModelRevision,
                ["model_session"] = com.ModelSession,
                ["model_file"] = st["model_file"],
                ["present_units"] = st["present_units"],
                ["model_locked"] = st["model_locked"],
                ["bridge_objects"] = BridgeNames("BridgeObject.GetNameList"),
                ["pending_bridge_updates"] = BridgeNames("BridgeObject.GetBridgeObjectsWithPendingChanges"),
                ["layout_lines"] = BridgeNames("LayoutLine.GetNameList"),
                ["deck_sections"] = BridgeNames("DeckSection.GetNameList"),
                ["lanes"] = BridgeNames("Lane.GetNameList"),
                ["materials"] = Engineering.Names(com, "PropMaterial.GetNameList"),
                ["frame_sections"] = Engineering.Names(com, "PropFrame.GetNameList"),
                ["load_patterns"] = Engineering.Names(com, "LoadPatterns.GetNameList"),
                ["load_cases"] = Engineering.Names(com, "LoadCases.GetNameList"),
                ["load_combos"] = Engineering.Names(com, "RespCombo.GetNameList"),
                ["points_count"] = Count("PointObj.Count"),
                ["frames_count"] = Count("FrameObj.Count"),
                ["areas_count"] = Count("AreaObj.Count")
            };
            if (!Equals(st["model_file"], com.ModelFile()) ||
                !Equals(st["present_units"], com.GetPresentUnitsName()) || !Equals(st["model_locked"], com.IsModelLocked()))
                throw new CsiError("Model changed during snapshot", CsiErrorCode.MODEL_CHANGED);
            return snapshot;
        }

        server.AddTool(new McpToolDef
        {
            Name = "snapshot_model_state",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = $"Capture a lightweight structural fingerprint of the current {com.Product} model before edits so diff_model_state can report exact before/after changes.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                lastSnapshot = null;
                lastSnapshot = CaptureModelSnapshot();
                return lastSnapshot;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "diff_model_state",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = $"Compare current {com.Product} model state against the last snapshot_model_state and return exact added/removed/changed components and revalidation requirements.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                if (lastSnapshot is null)
                    throw new CsiError("No baseline snapshot found. Call snapshot_model_state before editing.", CsiErrorCode.INVALID_ARGUMENT);

                var current = CaptureModelSnapshot();
                if (!Equals(current["model_session"], lastSnapshot["model_session"]) ||
                    !Equals(current["model_file"], lastSnapshot["model_file"]))
                    throw new CsiError("Snapshot belongs to a different model", CsiErrorCode.MODEL_CHANGED);
                var changed = new Dictionary<string, object?>();
                var unchanged = new List<string>();
                var listKeys = new[] { "materials", "frame_sections", "bridge_objects", "pending_bridge_updates", "layout_lines", "deck_sections", "lanes", "load_patterns", "load_cases", "load_combos" };

                foreach (var k in listKeys)
                {
                    if (!com.ProductCfg.IsBridge && k is "bridge_objects" or "pending_bridge_updates" or "layout_lines" or "deck_sections" or "lanes") continue;
                    var before = (lastSnapshot[k] as List<string>) ?? [];
                    var after = (current[k] as List<string>) ?? [];
                    var added = after.Except(before, StringComparer.OrdinalIgnoreCase).ToList();
                    var removed = before.Except(after, StringComparer.OrdinalIgnoreCase).ToList();
                    if (added.Count > 0 || removed.Count > 0)
                        changed[k] = new { added, removed };
                    else
                        unchanged.Add(k);
                }

                foreach (var k in new[] { "present_units", "model_locked", "points_count", "frames_count", "areas_count" })
                {
                    if (!Equals(lastSnapshot[k], current[k]))
                        changed[k] = new { before = lastSnapshot[k], after = current[k] };
                    else
                        unchanged.Add(k);
                }

                var pendingNow = (current["pending_bridge_updates"] as List<string>) ?? [];
                var revalidation = new List<string>();
                if (pendingNow.Count > 0) revalidation.Add("update_bridge_object required for: " + string.Join(", ", pendingNow));
                if (changed.Count > 0) revalidation.Add("Re-run analysis and design checks to refresh results.");

                return new Dictionary<string, object?>
                {
                    ["baseline_captured_at_utc"] = lastSnapshot["captured_at_utc"],
                    ["compared_at_utc"] = current["captured_at_utc"],
                    ["changed"] = changed,
                    ["unchanged"] = unchanged,
                    ["requires_revalidation"] = revalidation
                };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "audit_model",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = $"Comprehensive {com.Product} model health audit: lock state, pending updates, " +
                          "unanalyzed/failed load cases, active design codes, and element/component counts.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => com.Sta.RunAsync<object?>(() =>
            {
                var status = com.Status();
                if (status["connected"] is not true)
                    throw new CsiError($"Not connected to {com.Product} : call connect first");

                var warnings = new List<string>();
                var pending = com.ProductCfg.IsBridge ? Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges") : [];
                var lockedBridgeObjs = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsLockedForUpdate");
                var bridges = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetNameList");

                if (pending.Count > 0)
                    warnings.Add($"{pending.Count} bridge object(s) have pending changes and need update_bridge_object: [{string.Join(", ", pending)}]");

                var statusOut = com.Checked("Analyze.GetCaseStatus").Outputs;
                Verification.Cases(statusOut);
                var cNames = (CsiBridgeCom.Pick(statusOut, "name") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                var cCodes = (CsiBridgeCom.Pick(statusOut, "status") as List<object?>)?.Select(x => Convert.ToInt32(x ?? 0, CultureInfo.InvariantCulture)).ToList() ?? [];
                var notRun = new List<string>();
                var failed = new List<string>();
                for (int i = 0; i < Math.Min(cNames.Count, cCodes.Count); i++)
                {
                    if (cCodes[i] == 1) notRun.Add(cNames[i]);
                    else if (cCodes[i] is 2 or 3) failed.Add(cNames[i]);
                }

                if (failed.Count > 0)
                    warnings.Add($"{failed.Count} load case(s) could not start or did not finish: [{string.Join(", ", failed)}]");
                if (string.IsNullOrWhiteSpace(status.GetValueOrDefault("model_file")?.ToString()))
                    warnings.Add("Model has not been saved to disk yet (required before running analysis or checkpoints).");

                int SafeCount(string path)
                {
                    try { return Convert.ToInt32(com.Invoke(path).Ret ?? 0, CultureInfo.InvariantCulture); }
                    catch { return -1; }
                }

                return new Dictionary<string, object?>
                {
                    ["model_file"] = status.GetValueOrDefault("model_file"),
                    ["present_units"] = status.GetValueOrDefault("present_units"),
                    ["model_locked"] = status.GetValueOrDefault("model_locked"),
                    ["warnings_count"] = warnings.Count,
                    ["warnings"] = warnings,
                    ["bridge_objects"] = bridges,
                    ["bridge_objects_pending_update"] = pending,
                    ["bridge_objects_locked_for_update"] = lockedBridgeObjs,
                    ["counts"] = new Dictionary<string, int>
                    {
                        ["points"] = SafeCount("PointObj.Count"),
                        ["frames"] = SafeCount("FrameObj.Count"),
                        ["areas"] = SafeCount("AreaObj.Count"),
                        ["links"] = SafeCount("LinkObj.Count"),
                        ["tendons"] = SafeCount("TendonObj.Count"),
                        ["cables"] = SafeCount("CableObj.Count"),
                        ["load_patterns"] = SafeNameList(com, "LoadPatterns.GetNameList").Count,
                        ["load_cases"] = cNames.Count,
                        ["load_combos"] = SafeNameList(com, "RespCombo.GetNameList").Count
                    },
                    ["load_cases_not_run"] = notRun,
                    ["load_cases_failed_or_unfinished"] = failed
                };
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "survey_change_impact",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = "Survey what depends on a named item (material, deck_section, layout_line, load_pattern, load_case, bridge_object) before modifying or deleting it.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["item_type"] = Str("Type of item to survey", ["material", "deck_section", "layout_line", "load_pattern", "load_case", "bridge_object"]),
                ["name"] = Str("Exact name of the item")
            }, ["item_type", "name"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var itemType = RequireStr(args, "item_type");
                var name = RequireStr(args, "name");
                var impacts = new Dictionary<string, object?>
                {
                    ["item_type"] = itemType,
                    ["name"] = name,
                    ["model_locked"] = com.Status().GetValueOrDefault("model_locked")
                };

                var bridges = SafeNameList(com, "BridgeModeler_1.BridgeObject.GetNameList");
                if (itemType is "layout_line" or "deck_section" or "bridge_object")
                {
                    var dependentBridges = new List<string>();
                    foreach (var b in bridges)
                    {
                        if (itemType == "bridge_object" && b.Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            dependentBridges.Add(b);
                            continue;
                        }
                        if (itemType == "layout_line")
                        {
                            try
                            {
                                var ll = com.Invoke("BridgeModeler_1.BridgeObject.GetLayoutLine", new Dictionary<string, object?> { ["Name"] = b }).Outputs;
                                if (ll.Values.OfType<string>().Any(v => v.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                    dependentBridges.Add(b);
                            }
                            catch { }
                        }
                        else if (itemType == "deck_section")
                        {
                            try
                            {
                                var ds = com.Invoke("BridgeModeler_1.BridgeObject.GetDeckSectionAssigns", new Dictionary<string, object?> { ["Name"] = b }).Outputs;
                                if (ds.Values.OfType<List<object?>>().Any(l => l.Any(v => string.Equals(v?.ToString(), name, StringComparison.OrdinalIgnoreCase))))
                                    dependentBridges.Add(b);
                            }
                            catch { }
                        }
                    }
                    impacts["dependent_bridge_objects"] = dependentBridges;
                }

                if (itemType is "load_pattern" or "load_case")
                {
                    var combos = SafeNameList(com, "RespCombo.GetNameList");
                    var dependentCombos = new List<string>();
                    foreach (var cb in combos)
                    {
                        try
                        {
                            var cl = com.Invoke("RespCombo.GetCaseList", new Dictionary<string, object?> { ["Name"] = cb }).Outputs;
                            if (cl.Values.OfType<List<object?>>().Any(l => l.Any(v => string.Equals(v?.ToString(), name, StringComparison.OrdinalIgnoreCase))))
                                dependentCombos.Add(cb);
                        }
                        catch { }
                    }
                    impacts["dependent_load_combos"] = dependentCombos;
                }

                impacts["recommendation"] = "Create a checkpoint with save_checkpoint before applying destructive edits; unlock model if locked, then run update_bridge_object if Bridge Modeler components changed.";
                return impacts;
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "record_change",
            Toolset = "audit",
            ReadOnly = false,
            Description = $"Append an explicit entry to the local {com.Product} MCP change ledger (changes.jsonl) for traceability.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["category"] = Str("Change category (e.g. 'geometry', 'loads', 'sections', 'design')"),
                ["summary"] = Str("One-line description of the change"),
                ["affected_objects"] = ArrayOf("string", "Optional list of affected bridge/frame/load names"),
                ["details"] = Str("Optional extra details")
            }, ["category", "summary"]),
            Handler = args => Task.FromResult<object?>(safety.RecordChange(
                RequireStr(args, "category"),
                RequireStr(args, "summary"),
                null,
                GetStrList(args, "affected_objects"),
                GetStrOpt(args, "details")))
        });

        server.AddTool(new McpToolDef
        {
            Name = "get_change_records",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = "Read recent entries from the local CSI MCP change ledger.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["limit"] = Int("Maximum records to return", 50),
                ["category"] = Str("Optional category filter")
            }),
            Handler = args => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["records"] = safety.GetChangeRecords(GetInt(args, "limit", 50), GetStrOpt(args, "category"))
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "verify_ledger_integrity",
            Toolset = "audit",
            ReadOnly = true,
            Idempotent = true,
            Description = "Verify the SHA-256 hash chain across all entries in changes.jsonl to detect tampering or corruption.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => Task.FromResult<object?>(safety.VerifyLedgerIntegrity())
        });

        // --- Batch Execution ---
        var suggestions = new WorkflowSuggestions();
        suggestions.Register(server, baker, () => com.ProductCfg.Key);
        server.AddTool(new McpToolDef
        {
            Name = "batch_execute",
            Toolset = "meta",
            ReadOnly = false,
            Description = "Execute a sequence of MCP tool calls (including call_api) in one round-trip with optional automatic pre-batch checkpoint and stop-on-error.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["plan_only"] = Bool("Validate all steps without execution"),
                ["steps"] = ArrayOf("object", "Ordered list of {tool: string, args: object} steps"),
                ["stop_on_error"] = Bool("False permits independent reads after read errors. Failed prerequisites and writes always stop.", true),
                ["checkpoint_before"] = Bool($"Save a local {com.FileExt} checkpoint before running the batch", false),
                ["checkpoint_label"] = Str("Optional checkpoint label", null, "before_batch")
            }, ["steps"]),
            Handler = async args =>
            {
                if (args["steps"] is not JsonArray stepsArr || stepsArr.Count == 0)
                    throw new CsiError("steps must be a non-empty array");

                bool plan = (bool?)args["plan_only"] == true;
                var validated = ToolBaker.Plan(server, stepsArr.Select(s => new BakedStep
                {
                    Tool = (string?)s!["tool"] ?? throw new ArgumentException("Missing step tool"),
                    Args = s["args"]?.AsObject() ?? new()
                }).ToList(), plan);
                if (plan) return new { plan = validated };
                if (GetBool(args, "checkpoint_before", false) && !server.TryGetTool("save_checkpoint", out _))
                    throw new CsiError("Checkpoint tool disabled", CsiErrorCode.PERMISSION_DENIED);
                CheckpointMeta? cp = null;
                if (GetBool(args, "checkpoint_before", false))
                    cp = (CheckpointMeta?)await server.InvokeToolInternalAsync("save_checkpoint",
                        new() { ["label"] = GetStr(args, "checkpoint_label", "before_batch") });

                bool stopOnError = GetBool(args, "stop_on_error", true);
                var outcome = await ToolBaker.ExecutePlan(server, validated, 1, _ => !stopOnError);
                if (outcome["ok"] is true && cp == null) suggestions.Observe(validated);
                outcome["checkpoint"] = cp;
                return outcome;
            }
        });

        // --- Structured Task Reports ---
        server.AddTool(new McpToolDef
        {
            Name = "report_task_result",
            Toolset = "reports",
            ReadOnly = true,
            Description = $"Save a structured Markdown engineering report for a completed, failed, or cancelled {com.Product} job. Local file only; never modifies any model.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["task_id"] = Str("Unique job identifier (resending replaces that report)"),
                ["outcome"] = Str("Job outcome", ["completed", "failed", "cancelled"], "completed"),
                ["summary"] = Str("One-line report summary"),
                ["body"] = Str("Optional Markdown report body (tables, findings, results)")
            }, ["task_id", "outcome", "summary"]),
            Handler = args => com.Sta.RunAsync<object?>(() =>
            {
                var modelFile = com.Status().GetValueOrDefault("model_file")?.ToString();
                return safety.SaveReport(
                    RequireStr(args, "task_id"),
                    RequireStr(args, "outcome"),
                    RequireStr(args, "summary"),
                    GetStrOpt(args, "body"),
                    modelFile);
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "get_report_history",
            Toolset = "reports",
            ReadOnly = true,
            Idempotent = true,
            Description = $"List previously saved {com.Product} task reports.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["limit"] = Int("Maximum reports to return", 20)
            }),
            Handler = args => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["reports"] = safety.GetReportHistory(GetInt(args, "limit", 20))
            })
        });

        // --- ToolBaker (Reusable Parameterized Workflows) ---
        server.AddTool(new McpToolDef
        {
            Name = "save_baked_tool",
            Toolset = "toolbaker",
            ReadOnly = false,
            Description = $"Save a reusable parameterized {com.Product} workflow (steps of {{tool, args, continue_on_error}} with {{{{param}}}} placeholders).",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["name"] = Str("Unique baked tool name (letters, digits, - or _)"),
                ["description"] = Str("What this baked workflow does"),
                ["parameters"] = ArrayOf("string", "Optional list of parameter names used as {{param}} in step args"),
                ["steps"] = ArrayOf("object", "List of {tool: string, args: object, continue_on_error?: bool}")
            }, ["name", "description", "steps"]),
            Handler = args =>
            {
                var steps = new List<BakedStep>();
                if (args["steps"] is JsonArray ja)
                {
                    foreach (var item in ja)
                    {
                        if (item is JsonObject jo)
                        {
                            steps.Add(new BakedStep
                            {
                                Tool = jo["tool"]?.GetValue<string>() ?? "call_api",
                                Args = (jo["args"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject(),
                                ContinueOnError = jo["continue_on_error"]?.GetValue<bool>() ?? false
                            });
                        }
                    }
                }
                var def = baker.Save(RequireStr(args, "name"), RequireStr(args, "description"), GetStrList(args, "parameters") ?? [], steps, com.ProductCfg.Key);
                return Task.FromResult<object?>(def);
            }
        });

        server.AddTool(new McpToolDef
        {
            Name = "list_baked_tools",
            Toolset = "toolbaker",
            ReadOnly = true,
            Idempotent = true,
            Description = $"List all saved personal {com.Product} baked tools.",
            InputSchema = SchemaBuilder.Object(),
            Handler = _ => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["baked_tools"] = baker.List()
            })
        });

        server.AddTool(new McpToolDef
        {
            Name = "run_baked_tool",
            Toolset = "toolbaker",
            ReadOnly = false,
            Description = "Execute a saved baked tool by name, substituting {{param}} placeholders with params.",
            InputSchema = SchemaBuilder.Object(new()
            {
                ["name"] = Str("Baked tool name"),
                ["plan_only"] = Bool("Resolve and validate without executing"),
                ["start_step"] = Int("Resume after read-only steps only", 1),
                ["params"] = SchemaBuilder.Object()
            }, ["name"]),
            Handler = async args => await baker.RunAsync(server, RequireStr(args, "name"), args["params"] as JsonObject, GetBool(args, "plan_only", false), GetInt(args, "start_step", 1))
        });

        server.AddTool(new McpToolDef
        {
            Name = "delete_baked_tool",
            Toolset = "toolbaker",
            ReadOnly = false,
            Destructive = true,
            Description = "Delete a saved baked tool by name.",
            InputSchema = SchemaBuilder.Object(new() { ["name"] = Str("Baked tool name") }, ["name"]),
            Handler = args =>
            {
                var name = RequireStr(args, "name");
                return Task.FromResult<object?>(new Dictionary<string, object?>
                {
                    ["deleted"] = baker.Delete(name),
                    ["name"] = name
                });
            }
        });

        // Only expose prompts whose dependencies survived profile and toolset filtering.
        bool Has(params string[] names) => names.All(n => server.TryGetTool(n, out _));
        if (Has("status", "list_tables", "get_table"))
            server.AddPrompt(new McpPromptDef
            {
                Name = "inspect_model",
                Description = $"Inspect the active {com.ProductCfg.DisplayName} model without edits.",
                Render = _ => "Confirm the path and units with `status`. Discover available tables with `list_tables` and inspect relevant rows with `get_table`. Report data gaps."
            });
        if (!com.ProductCfg.IsBridge) return;
        if (Has("health","bridge_summary","audit_model","list_load_patterns","list_load_cases","report_task_result","audit_bridge_demands"))
        server.AddPrompt(new McpPromptDef
        {
            Name = "bridge_model_audit",
            Description = "Run a comprehensive health, pending-update, load-case, and design-code audit of the open CSiBridge model.",
            Render = _ =>
                "1. Call `health` and `bridge_summary` to inspect the active CSiBridge model.\n" +
                "2. Call `audit_model` to check pending bridge object updates, lock state, unanalyzed/failed load cases, and element counts.\n" +
                "3. Call `list_load_patterns` and `list_load_cases`. Run `audit_bridge_demands` for each bridge.\n" +
                "4. Summarize all findings and warnings, and save a structured report via `report_task_result`."
        });

        if (Has("status","save_checkpoint","survey_change_impact","set_model_locked","search_api","api_doc","call_api","edit_table","update_bridge_object","record_change","audit_model"))
        server.AddPrompt(new McpPromptDef
        {
            Name = "safe_bridge_edit",
            Description = "Safe CSiBridge edit workflow: checkpoint -> impact survey -> unlock -> edit -> update bridge object -> verify.",
            Arguments = [new McpPromptArg { Name = "change_goal", Description = "Describe the intended model edit", Required = true }],
            Render = args =>
            {
                var goal = args["change_goal"]?.GetValue<string>() ?? "(unspecified edit)";
                return
                    $"Goal: {goal}\n\n" +
                    "Follow this safe CSiBridge editing loop:\n" +
                    "1. Call `status` and `save_checkpoint` before making any modification.\n" +
                    "2. Call `survey_change_impact` on the target material, deck section, layout line, load pattern, or bridge object.\n" +
                    "3. If the model is locked, explain result loss and obtain approval before using `set_model_locked` with explicit destructive confirmation.\n" +
                    "4. Look up exact API signatures with `search_api` / `api_doc`, then apply edits via `call_api` or `edit_table`.\n" +
                    "5. If Bridge Modeler objects were edited, call `update_bridge_object`.\n" +
                    "6. Record the change with `record_change` and verify with `audit_model`.";
            }
        });

        if (Has("get_bridge_super_cut_results","get_results","report_task_result"))
        server.AddPrompt(new McpPromptDef
        {
            Name = "superstructure_results_review",
            Description = "Review bridge superstructure cut forces, stresses, base reactions, and modal periods.",
            Arguments = [new McpPromptArg { Name = "bridge_name", Description = "Bridge object name", Required = true }],
            Render = args =>
            {
                var b = args["bridge_name"]?.GetValue<string>() ?? "BOBJ1";
                return
                    $"Review structural results for bridge object `{b}`:\n" +
                    $"1. Call `get_bridge_super_cut_results(bridge_name='{b}', kind='locations')` to inspect cut stations.\n" +
                    $"2. Query key cuts (abutments, mid-spans, piers) with `get_bridge_super_cut_results(kind='forces')` and `kind='longit_stress'`.\n" +
                    "3. Call `get_results(function='base_react')` and `get_results(function='modal_periods')`.\n" +
                    "4. Present a concise summary table and save it via `report_task_result`.";
            }
        });

        if (Has("list_load_cases","search_api","api_doc","list_tables","get_table"))
        server.AddPrompt(new McpPromptDef
        {
            Name = "staged_construction_check",
            Description = "Inspect staged construction load cases, active segments, and survey point deflections.",
            Render = _ =>
                "1. Call `list_load_cases` and identify all Nonlinear Staged Construction load cases.\n" +
                "2. Use `search_api('StagedConstruction')` and `api_doc('BridgeModeler_1.BridgeObject.GetActiveSegments')` / `GetSurveyPointsDeflections`.\n" +
                "3. Inspect relevant database tables via `list_tables(contains='Stage')` and `get_table`.\n" +
                "4. Summarize construction stage sequence, active segments, and key deflections."
        });
    }

    private static List<string> SafeNameList(CsiBridgeCom com, string path)
    {
        if (!com.ProductCfg.IsBridge && path.StartsWith("Bridge")) return [];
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

    private static List<string>? GetStrList(JsonObject args, string key)
    {
        if (args[key] is not JsonArray ja) return null;
        return ja.Select(x => x?.GetValue<string>() ?? "").ToList();
    }
}
