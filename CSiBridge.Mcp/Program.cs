using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSiBridge.Mcp;

internal static class Program
{
    private static readonly Dictionary<string, HashSet<string>> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["minimal"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "open_model", "new_blank_model", "new_bridge_model", "save_model", "set_units", "set_model_locked",
            "run_analysis", "list_tables", "table_fields", "get_table", "edit_table",
            "get_results", "call_api", "search_api", "api_doc"
        },
        ["modeling"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "open_model", "new_blank_model", "new_bridge_model", "save_model", "set_units", "set_model_locked",
            "bridge_summary", "update_bridge_object", "generate_default_bridge_loads",
            "save_checkpoint", "manage_checkpoints", "survey_change_impact", "audit_model",
            "list_tables", "table_fields", "get_table", "edit_table", "call_api", "search_api", "api_doc"
        },
        ["analysis"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "preflight_check", "get_bridge_context",
            "list_load_patterns", "list_load_cases", "run_analysis", "run_design", "bridge_design_codes",
            "get_results", "get_bridge_super_cut_results", "get_bridge_substructure_results",
            "list_tables", "get_table", "audit_model", "report_task_result"
        },
        ["results"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "health", "connect", "disconnect", "status", "get_bridge_context", "bridge_summary", "audit_model",
            "list_load_patterns", "list_load_cases", "list_tables", "table_fields", "get_table",
            "get_results", "get_bridge_super_cut_results", "get_bridge_substructure_results",
            "report_task_result", "get_report_history", "list_manuals"
        }
    };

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
        bool readOnly = false;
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
                case "--read-only":
                    readOnly = true;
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
        if (!selftest && cliTool is null)
        {
            rawStdout = Console.OpenStandardOutput();
            Console.SetOut(Console.Error);
        }

        Console.Error.WriteLine("\nCSiBridge MCP / CLI Gateway (C# / .NET 10)");
        Console.Error.WriteLine($"Mode : {(readOnly ? "READ-ONLY" : "FULL")} | Profile : {profile} | Timeout : {toolTimeoutSec}s\n");

        using var com = new CsiBridgeCom();
        var docs = new CsiDocs(com.InstallDir);
        var safety = new TargetSafety();
        var baker = new ToolBaker();
        var server = new McpServer("csi-csibridge", "1.3.0", new McpServerOptions
        {
            ReadOnlyMode = readOnly,
            EnabledToolsets = toolsets,
            AllowedToolNames = Profiles.TryGetValue(profile, out var profSet) ? profSet : null,
            MaxResponseChars = maxResponseChars,
            ToolTimeoutSeconds = toolTimeoutSec
        });

        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, safety, baker);

        if (cliTool is not null)
            return await RunCliAsync(server, com, cliTool, cliArgsJson);

        if (selftest)
        {
            await RunSelftestAsync(com, docs, server);
            return 0;
        }

        await server.RunStdioAsync(Console.OpenStandardInput(), rawStdout);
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
            : (JsonNode.Parse(argsJson) as JsonObject ?? throw new ArgumentException("CLI arguments must be a JSON object"));

        // Auto-attach for convenience in CLI mode when calling a model-requiring tool
        if (toolName is not ("connect" or "health" or "status" or "list_available_targets" or "search_api" or "api_doc" or "list_manuals" or "list_baked_tools" or "get_report_history" or "get_change_records"))
        {
            try { await com.Sta.RunAsync(() => com.Connect("attach")); } catch { }
        }

        var result = await server.InvokeToolInternalAsync(toolName, parsed);
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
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

        bool handshakeOk = initResp is not null && initResp.Contains("csi-csibridge") &&
                           toolsResp is not null && toolsResp.Contains("\"annotations\"") &&
                           promptsResp is not null && promptsResp.Contains("bridge_model_audit");

        var comSummary = com.Sta.Run(() =>
        {
            var info = new Dictionary<string, object?>
            {
                ["product"] = CsiBridgeCom.Product,
                ["install_dir"] = com.InstallDir,
                ["available"] = com.IsAvailable,
                ["init_error"] = com.InitError,
                ["oapi_version"] = com.GetOapiVersion(),
                ["plugin_instances_detected"] = CsiBridgeCom.DiscoverPluginInstances().Count,
                ["headless_mcp_handshake_ok"] = handshakeOk,
                ["read_only_mode"] = server.Options.ReadOnlyMode,
                ["mcp_tools_registered"] = server.Tools.Count,
                ["mcp_prompts_registered"] = server.Prompts.Count,
                ["toolsets"] = server.Tools.GroupBy(t => t.Toolset).ToDictionary(g => g.Key, g => g.Count())
            };

            if (com.IsAvailable)
            {
                info["interfaces_reachable"] = com.ClassPaths().Count;
                foreach (var p in SelftestPaths)
                {
                    var lookup = com.FindMethod(p);
                    info[p] = CsiBridgeCom.Describe(lookup.Method)
                        .Select(d => new[] { d["name"], d["direction"], d["type"] })
                        .ToList();
                }
            }

            return info;
        });

        Console.WriteLine(JsonSerializer.Serialize(comSummary, opts));

        if (com.IsAvailable)
        {
            var sw = Stopwatch.StartNew();
            var idx = docs.GetIndex();
            sw.Stop();
            Console.WriteLine($"docs index : {idx.Count} functions in {sw.Elapsed.TotalSeconds:F1} s");
            Console.WriteLine($"manuals catalog : {docs.ListManuals().Count} PDF manuals indexed from BridgeDocs.xml");
        }
    }

    private static void PrintHelp()
    {
        Console.Error.WriteLine("""
            Usage:
              CSiBridge.Mcp [options]                 Run MCP stdio server
              CSiBridge.Mcp --selftest [options]      Verify headless MCP handshake, COM reflection & CHM index
              CSiBridge.Mcp cli list                  List all available CLI/MCP tools
              CSiBridge.Mcp cli <tool> ['{"k":"v"}']  Invoke any tool directly from the shell (zero MCP token overhead)

            Options:
              --read-only                  Expose only read-only query, audit, results & docs tools (25 tools)
              --profile <name>             minimal (21), modeling (26), analysis (18), results (18), or full (47, default)
              --toolsets <csv>             Comma-separated toolsets: core,bridge,tables,results,docs,meta,audit,checkpoints,reports,toolbaker
              --max-response-chars <int>   Spill oversized JSON responses to temp file (default 120000)
              --tool-timeout-sec <int>     Per-tool execution timeout in seconds (default 300; 0 = none)
            """);
    }
}
