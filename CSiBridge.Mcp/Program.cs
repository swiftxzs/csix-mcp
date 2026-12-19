using System.Diagnostics;
using System.Text.Json;

namespace CSiBridge.Mcp;

internal static class Program
{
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
        bool selftest = false;
        bool readOnly = false;
        HashSet<string>? toolsets = null;
        int maxResponseChars = 120_000;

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
                case "--toolsets" when i + 1 < args.Length:
                    toolsets = args[++i]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;
                case "--max-response-chars" when i + 1 < args.Length && int.TryParse(args[++i], out var budget):
                    maxResponseChars = budget;
                    break;
                case "--help" or "-h":
                    Console.Error.WriteLine("Usage : CSiBridge.Mcp [--selftest] [--read-only] [--toolsets core,bridge,tables,results,docs,meta,audit,checkpoints,reports,toolbaker] [--max-response-chars 120000]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    Console.Error.WriteLine("Usage : CSiBridge.Mcp [--selftest] [--read-only] [--toolsets <csv>] [--max-response-chars <int>]");
                    return 1;
            }
        }

        Console.Error.WriteLine("\nCSiBridge MCP server (C# / .NET 10)");
        Console.Error.WriteLine($"Mode : {(readOnly ? "READ-ONLY" : "FULL")} | Toolsets : {(toolsets is null ? "all" : string.Join(',', toolsets))}\n");

        var com = new CsiBridgeCom();
        var docs = new CsiDocs(com.InstallDir);
        var safety = new TargetSafety();
        var baker = new ToolBaker();
        var server = new McpServer("csi-csibridge", "1.1.0", new McpServerOptions
        {
            ReadOnlyMode = readOnly,
            EnabledToolsets = toolsets,
            MaxResponseChars = maxResponseChars
        });

        CsiBridgeTools.RegisterAll(server, com, docs);
        RvtStyleTools.RegisterAll(server, com, docs, safety, baker);

        if (selftest)
        {
            RunSelftest(com, docs, server);
            return 0;
        }

        await server.RunStdioAsync();
        return 0;
    }

    private static void RunSelftest(CsiBridgeCom com, CsiDocs docs, McpServer server)
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };

        var comSummary = com.Sta.Run(() =>
        {
            var info = new Dictionary<string, object?>
            {
                ["product"] = CsiBridgeCom.Product,
                ["install_dir"] = com.InstallDir,
                ["oapi_version"] = com.GetOapiVersion(),
                ["interfaces_reachable"] = com.ClassPaths().Count,
                ["read_only_mode"] = server.Options.ReadOnlyMode,
                ["mcp_tools_registered"] = server.Tools.Count,
                ["mcp_prompts_registered"] = server.Prompts.Count,
                ["toolsets"] = server.Tools.GroupBy(t => t.Toolset).ToDictionary(g => g.Key, g => g.Count())
            };

            foreach (var p in SelftestPaths)
            {
                var lookup = com.FindMethod(p);
                info[p] = CsiBridgeCom.Describe(lookup.Method)
                    .Select(d => new[] { d["name"], d["direction"], d["type"] })
                    .ToList();
            }

            return info;
        });

        Console.WriteLine(JsonSerializer.Serialize(comSummary, opts));

        var sw = Stopwatch.StartNew();
        var idx = docs.GetIndex();
        sw.Stop();
        Console.WriteLine($"docs index : {idx.Count} functions in {sw.Elapsed.TotalSeconds:F1} s");

        var manuals = docs.ListManuals();
        Console.WriteLine($"manuals catalog : {manuals.Count} PDF manuals indexed from BridgeDocs.xml");
    }
}
