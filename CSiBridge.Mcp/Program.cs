using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSiBridge.Mcp;

internal static class Program
{
    internal static readonly string AppVersion = typeof(Program).Assembly.GetName().Version!.ToString(3);

    private static readonly Dictionary<string, HashSet<string>> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["minimal"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "stories", "get_model_context", "verify_analysis", "list_tables", "get_table", "get_results", "search_api", "api_doc"
        },
        ["compact"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "configuration_doctor", "connect", "disconnect", "status", "get_model_profile",
            "preflight_check", "audit_structural_model", "list_tables", "get_table", "get_results",
            "summarize_results", "review_model", "render_frame_view", "run_analysis", "save_model",
            "search_api", "call_api"
        },
        ["advanced"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_model_context",
            "call_api", "inspect_api", "search_api", "api_doc", "get_table", "table_fields",
            "list_tables", "edit_table", "save_checkpoint", "save_model", "batch_execute", "verify_analysis"
        },
        ["modeling"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "open_model", "new_blank_model", "new_bridge_model", "save_model", "set_units", "set_model_locked",
            "bridge_summary", "update_bridge_object", "generate_default_bridge_loads", "audit_bridge_demands", "validate_bridge_design",
            "save_checkpoint", "manage_checkpoints", "survey_change_impact", "audit_model",
            "list_tables", "table_fields", "get_table", "edit_table", "get_model_context", "search_api", "api_doc"
        },
        ["analysis"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "get_model_context", "verify_analysis", "list_load_patterns", "list_load_cases", "run_analysis", "run_design", "run_bridge_design_batches", "start_bridge_design_job", "resume_bridge_design_job", "cancel_bridge_design_job", "get_bridge_design_job", "list_bridge_design_jobs", "cleanup_bridge_design_job", "bridge_design_codes",
            "get_results", "summarize_results", "stories", "modal_summary", "audit_bridge_demands", "validate_bridge_design", "get_bridge_super_cut_results", "get_bridge_substructure_results",
            "list_tables", "get_table", "audit_model", "report_task_result"
        },
        ["results"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "get_bridge_context", "bridge_summary", "audit_model",
            "get_model_context", "verify_analysis", "list_load_patterns", "list_load_cases", "list_tables", "table_fields", "get_table",
            "get_results", "summarize_results", "stories", "modal_summary", "audit_bridge_demands", "validate_bridge_design", "get_bridge_super_cut_results", "get_bridge_substructure_results",
            "report_task_result", "get_report_history", "list_manuals"
        }
    };

    internal static IReadOnlyDictionary<string, HashSet<string>> ProfileTools => Profiles;

    static Program()
    {
        foreach (string profile in new[] { "analysis", "results" })
            Profiles[profile].UnionWith(["get_time_history_envelope", "get_pushover_steps", "get_buckling_factors", "inspect_sap_member", "get_force_envelope", "get_critical_results", "compare_models", "compare_analysis_results", "check_equilibrium", "review_model"]);
        Profiles["modeling"].UnionWith(["inspect_sap_member", "preview_structure", "generate_structure", "select_objects"]);
        foreach (string profile in new[] { "analysis", "results" })
            Profiles[profile].UnionWith(["get_bridge_envelope", "export_bridge_design_diagnostics", "get_bridge_design_status", "get_bridge_design_diagnostics", "get_bridge_design_results",
                "get_bridge_rating_results", "inspect_construction_stages", "inspect_moving_loads", "inspect_prestress",
                "audit_story_results", "get_story_drifts", "get_story_forces", "get_story_stiffness", "get_diaphragm_assignments", "get_mass_rigidity_centers",
                "get_pier_spandrel_results", "get_modal_mass_participation", "get_hinge_states", "get_buckling_modes",
                "get_pushover_curve", "get_cable_assignments", "get_frame_design_results"]);
        foreach (var allowed in Profiles.Values) allowed.Add("configuration_doctor");
        foreach (string profile in new[] { "analysis", "modeling", "results" })
            Profiles[profile].UnionWith(["audit_moving_loads", "audit_prestress", "validate_staged_construction", "render_frame_view", "capture_model_view", "get_selection", "export_engineering_report", "benchmark_tools", "get_model_profile", "measure_distance", "material_takeoff", "group_by_elevation", "inspect_model_region", "query_objects", "get_object_properties", "audit_structural_model", "check_connectivity",
                "find_duplicate_objects", "find_unconnected_objects", "check_restraints", "check_load_assignments",
                "check_load_combinations", "get_solver_diagnostics", "get_design_summary"]);
    }

    private static readonly string[] SelftestPaths =
    [
        "FrameObj.AddByCoord",
        "DatabaseTables.GetTableForDisplayArray",
        "DatabaseTables.ApplyEditedTables",
        "Analyze.GetCaseStatus",
        "Results.BaseReact",
        "Results.ModalPeriod",
        "Results.BridgeSuperCutForces",
        "Results.BridgeSuperCutLongitStress",
        "Results.BridgeSuperCutPrincStressWeb",
        "DesignConcrete.StartDesign",
        "DesignSteel.StartDesign",
        "DesignConcreteShell.StartDesign",
        "BridgeDesign.GetCodeSuper",
        "BridgeObj.GetNameList",
        "BridgeModeler_1.NewBridgeModel",
        "BridgeModeler_1.DefaultBridgeLoadCasesAndRequests",
        "BridgeModeler_1.BridgeObject.GetNameList",
        "BridgeModeler_1.BridgeObject.Update",
        "BridgeModeler_1.LayoutLine.GetNameList",
        "BridgeModeler_1.Lane.GetNameList",
        "BridgeModeler_1.DeckSection.GetNameList",
        "BridgeAdvancedSuper.CountSuperCut",
        "BridgeAdvancedSubstr.GetRequestedBents",
        "LoadCases.Moving.SetLoads",
        "LoadPatterns.AutoWindBridge.GetAASHTO2020",
        "File.Save"
    ];

    private static async Task<int> Main(string[] args)
    {
        try
        {
            return await RunAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[fatal] {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        bool selftest = false;
        bool benchmark = false;
        bool readOnly = false;
        int maxRisk = 5;
        bool noToast = false;
        string productName = "csibridge";
        string profile = "full";
        HashSet<string>? toolsets = null;
        int maxResponseChars = 120_000;
        int toolTimeoutSec = 300;
        string? cliTool = null;
        string? cliArgsJson = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--selftest":
                    selftest = true;
                    break;
                case "--benchmark":
                    benchmark = true;
                    break;
                case "--no-toast":
                    noToast = true;
                    break;
                case "--max-risk" when i + 1 < args.Length && int.TryParse(args[++i], out maxRisk) && maxRisk is >= 0 and <= 5:
                    break;
                case "--read-only":
                    readOnly = true;
                    break;
                case "--product" when i + 1 < args.Length:
                    productName = args[++i];
                    break;
                case "--profile" when i + 1 < args.Length:
                    profile = args[++i].ToLowerInvariant();
                    break;
                case "--toolsets" when i + 1 < args.Length:
                    toolsets = args[++i]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;
                case "--max-response-chars" when i + 1 < args.Length && int.TryParse(args[++i], out var budget):
                    maxResponseChars = budget;
                    break;
                case "--tool-timeout-sec" when i + 1 < args.Length && int.TryParse(args[++i], out var timeout):
                    toolTimeoutSec = timeout;
                    break;
                case "cli" when i + 1 < args.Length:
                    cliTool = args[++i];
                    if (i + 1 < args.Length) cliArgsJson = args[++i];
                    break;
                case "--help" or "-h":
                    PrintHelp();
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    PrintHelp();
                    return 1;
            }
        }

        // Preserve raw stdout stream for MCP JSON-RPC and redirect Console.Out -> Console.Error in stdio mode
        // so no stray Console.WriteLine or dependency output can ever corrupt the JSON-RPC stream.
        Stream? rawStdout = null;
        if (!selftest && !benchmark && cliTool is null)
        {
            rawStdout = Console.OpenStandardOutput();
            Console.SetOut(Console.Error);
        }

        if (!Profiles.TryGetValue(profile, out var profSet) && profile != "full")
            throw new ArgumentException($"Unknown profile '{profile}'. Supported: {string.Join(", ", Profiles.Keys)}, full");

        if (toolTimeoutSec < 0) throw new ArgumentException("Invalid deadline");
        readOnly |= profile is "minimal" or "results" || maxRisk <= 1;
        bool unified = productName.Equals("all", StringComparison.OrdinalIgnoreCase) ||
            productName.Equals("auto", StringComparison.OrdinalIgnoreCase);
        var productCfg = unified
            ? ProductConfig.All.FirstOrDefault(p =>
            {
                try { using var probe = new CsiBridgeCom(p); return probe.IsAvailable; }
                catch { return false; }
            }) ?? ProductConfig.CSiBridge
            : ProductConfig.Resolve(productName);
        if ((productCfg.IsBridge || unified) && profile == "analysis")
            profSet = new HashSet<string>(profSet!, StringComparer.OrdinalIgnoreCase) { "save_model" };
        Console.Error.WriteLine($"\n{(unified ? "CSI Unified" : productCfg.DisplayName)} MCP / CLI Gateway (C# / .NET 10)");
        Console.Error.WriteLine($"Product : {(unified ? $"all (initial: {productCfg.DisplayName})" : productCfg.DisplayName)} | Mode : {(readOnly ? "READ-ONLY" : "FULL")} | Profile : {profile} | Timeout : {toolTimeoutSec}s\n");

        using var toast = new ActivityToast(enabled: !noToast && !selftest && !benchmark, unified ? "CSI" : productCfg.DisplayName);
        using var com = new CsiBridgeCom(productCfg, unifiedMode: unified);
        var docs = new CsiDocs(com.InstallDir, productCfg);
        var safety = new TargetSafety();
        var baker = new ToolBaker();
        var server = new McpServer(unified ? "csix-all" : $"csix-{productCfg.Key}", Program.AppVersion, new McpServerOptions
        {
            ReadOnlyMode = readOnly,
            MaxRisk = readOnly ? Math.Min(maxRisk, 1) : maxRisk,
            EnabledToolsets = toolsets,
            AllowedToolNames = profSet,
            MaxResponseChars = maxResponseChars,
            ToolTimeoutSeconds = toolTimeoutSec,
            ProductDisplayName = unified ? "CSI" : productCfg.DisplayName
        }, toast);

        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, safety, baker);

        if (benchmark)
        {
            if (maxRisk == 0) throw new ArgumentException("Benchmark requires model inspection access");
            return RunBenchmark(com);
        }

        if (cliTool is not null)
            return await RunCliAsync(server, com, cliTool, cliArgsJson);

        if (selftest)
        {
            await RunSelftestAsync(com, docs, server);
            return 0;
        }

        // Non-blocking background update check (never delays stdio startup or auto-installs)
        _ = Task.Run(async () =>
        {
            var upd = await new UpdateChecker(Program.AppVersion).CheckAsync();
            if (upd.UpdateAvailable && !string.IsNullOrWhiteSpace(upd.LatestVersion))
            {
                Console.Error.WriteLine($"[update] New version v{upd.LatestVersion} available (current v{upd.CurrentVersion}): {upd.ReleaseUrl}");
                toast.NotifyComplete($"Update available: v{upd.LatestVersion}", ok: true, 0, upd.ReleaseUrl);
            }
        });

        await server.RunStdioAsync(Console.OpenStandardInput(), rawStdout);
        return 0;
    }

    private static int RunBenchmark(CsiBridgeCom com)
    {
        var result = com.Sta.Run(() =>
        {
            com.Connect("attach");
            var transport = com.TransportMode;
            const int iterations = 50;
            var samples = new List<double>(iterations);
            for (int i = 0; i < iterations; i++)
            {
                var sw = Stopwatch.StartNew();
                com.Invoke("GetPresentUnits");
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            return new Dictionary<string, object?>
            {
                ["transport"] = transport,
                ["iterations"] = iterations,
                ["method"] = "GetPresentUnits",
                ["p50_ms"] = Math.Round(samples[iterations / 2], 3),
                ["p95_ms"] = Math.Round(samples[(int)(iterations * 0.95)], 3),
                ["p99_ms"] = Math.Round(samples[iterations - 1], 3),
                ["avg_ms"] = Math.Round(samples.Average(), 3)
            };
        });
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static async Task<int> RunCliAsync(McpServer server, CsiBridgeCom com, string toolName, string? argsJson)
    {
        if (toolName.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var t in server.Tools.OrderBy(t => t.Toolset).ThenBy(t => t.Name))
                Console.WriteLine($"{t.Name,-34} [{t.Toolset,-11}] {(t.ReadOnly ? "RO" : "RW")}  {t.Description[..Math.Min(70, t.Description.Length)]}");
            return 0;
        }

        var parsed = string.IsNullOrWhiteSpace(argsJson)
            ? new JsonObject()
            : (JsonNode.Parse(argsJson, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject ?? throw new ArgumentException("CLI arguments must be a JSON object"));

        if (!server.TryGetTool(toolName, out _)) throw new ArgumentException("Unknown or disabled tool");
        var reply = await server.HandleToolsCallAsync(new JsonObject { ["name"] = toolName, ["arguments"] = parsed }, async () =>
        {
            if (toolName is not ("get_bridge_envelope" or "export_bridge_design_diagnostics" or "export_engineering_report" or "cancel_bridge_design_job" or "compare_models" or "compare_analysis_results" or "list_bridge_design_jobs" or "get_bridge_design_job" or "cleanup_bridge_design_job" or "configuration_doctor" or "connect" or "switch_target" or "health" or "status" or "list_available_targets" or "search_api" or "api_doc" or "inspect_api" or "list_manuals" or "list_baked_tools" or "get_report_history" or "get_change_records" or "verify_ledger_integrity" or "save_baked_tool" or "delete_baked_tool")
                && !(toolName == "check_equilibrium" && (bool?)parsed["from_model"] != true)
                && (bool?)parsed["plan_only"] != true)
                await com.Sta.RunAsync(() => com.Connect("attach"));
        });
        var body = JsonSerializer.SerializeToNode(reply)!;
        Console.WriteLine((string?)body["content"]![0]!["text"]);
        return (bool)body["isError"]! ? 1 : 0;
    }

    private static async Task RunSelftestAsync(CsiBridgeCom com, CsiDocs docs, McpServer server)
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };

        // 1. Headless MCP JSON-RPC handshake test (no CSiBridge launch required)
        var initResp = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"selftest","version":"1.0"}}}""");
        var toolsResp = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        var promptsResp = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":3,"method":"prompts/list","params":{}}""");

        bool handshakeOk = initResp is not null && initResp.Contains(com.UnifiedMode ? "csix-all" : $"csix-{com.ProductCfg.Key}") &&
                           toolsResp is not null && toolsResp.Contains("\"annotations\"") &&
                           promptsResp is not null && promptsResp.Contains("\"prompts\"");

        var comSummary = com.Sta.Run(() =>
        {
            var info = new Dictionary<string, object?>
            {
                ["product"] = com.Product,
                ["version"] = AppVersion,
                ["install_dir"] = com.InstallDir,
                ["available"] = com.IsAvailable,
                ["init_error"] = com.InitError,
                ["oapi_version"] = com.GetOapiVersion(),
                ["plugin_instances_detected"] = com.DiscoverPluginInstances().Count,
                ["headless_mcp_handshake_ok"] = handshakeOk,
                ["read_only_mode"] = server.Options.ReadOnlyMode,
                ["mcp_tools_registered"] = server.Tools.Count,
                ["mcp_prompts_registered"] = server.Prompts.Count,
                ["toolsets"] = server.Tools.GroupBy(t => t.Toolset).ToDictionary(g => g.Key, g => g.Count())
            };

            if (com.IsAvailable)
            {
                info["interfaces_reachable"] = com.ClassPaths().Count;
                foreach (var p in com.ProductCfg.SelftestPaths)
                {
                    var lookup = com.FindMethod(p);
                    info[p] = CsiBridgeCom.Describe(lookup.Method)
                        .Select(d => new[] { d["name"], d["direction"], d["type"] })
                        .ToList();
                }
            }

            return info;
        });

        if (com.IsAvailable)
        {
            var sw = Stopwatch.StartNew();
            var idx = docs.GetIndex();
            sw.Stop();
            comSummary["docs_index_functions"] = idx.Count;
            comSummary["docs_index_seconds"] = sw.Elapsed.TotalSeconds;
            comSummary["pdf_manuals"] = docs.ListManuals().Count;
        }
        Console.WriteLine(JsonSerializer.Serialize(comSummary, opts));
    }

    private static void PrintHelp()
    {
        Console.Error.WriteLine("""
            Usage:
              csix [options]                          Run MCP stdio server
              csix --selftest [options]               Verify headless MCP handshake, COM reflection & CHM index
              csix --benchmark [options]              Benchmark p50/p95/p99 latency on active COM or Named Pipe session
              csix cli list                           List all available CLI/MCP tools
              csix cli <tool> ['{"k":"v"}']           Invoke any tool directly from the shell (zero MCP token overhead)

            Options:
              --product <name>             csibridge (default), sap2000, etabs, or all (unified single server)
              --read-only                  Expose only read-only query, audit, results & docs tools
              --profile <name>             minimal, compact, modeling, analysis, results, advanced or full (default)
              --max-risk <0..5>            Host permission ceiling (default 5)
              --no-toast                   Disable the live bottom-right Activity Toast HUD window
              --toolsets <csv>             Comma-separated toolsets: core,bridge,tables,results,docs,meta,audit,checkpoints,reports,toolbaker,inspection
              --max-response-chars <int>   Spill oversized JSON responses to temp file (default 120000)
              --tool-timeout-sec <int>     Per-tool execution timeout in seconds (default 300; 0 = none)
            """);
    }
}
