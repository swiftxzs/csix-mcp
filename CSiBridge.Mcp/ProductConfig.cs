namespace CSiBridge.Mcp;

public sealed record DesignSpec(string Obj, string StartMethod, string TableWord);

/// <summary>
/// Product definition for unified CSI support (CSiBridge, SAP2000, ETABS).
/// </summary>
public sealed class ProductConfig
{
    public required string Key { get; init; }           // csibridge | sap2000 | etabs
    public required string DisplayName { get; init; }   // CSiBridge | SAP2000 | ETABS
    public required string ProgId { get; init; }
    public required string DllName { get; init; }
    public required string Namespace { get; init; }
    public required string FolderPrefix { get; init; }
    public required string ProcessName { get; init; }
    public required string EnvVar { get; init; }
    public required string FileExt { get; init; }
    public required string AllExtensions { get; init; }
    public required string[] ChmFiles { get; init; }
    public required Dictionary<string, DesignSpec> DesignKinds { get; init; }
    public required Dictionary<string, string> ExtraResultAliases { get; init; }
    public required string[] SelftestPaths { get; init; }

    public bool IsBridge => Key == "csibridge";
    public bool IsEtabs => Key == "etabs";
    public bool IsSap2000 => Key == "sap2000";

    public static readonly ProductConfig CSiBridge = new()
    {
        Key = "csibridge",
        DisplayName = "CSiBridge",
        ProgId = "CSI.CSiBridge.API.SapObject",
        DllName = "CSiBridge1.dll",
        Namespace = "CSiBridge1",
        FolderPrefix = "CSiBridge",
        ProcessName = "CSiBridge",
        EnvVar = "CSIBRIDGE_DIR",
        FileExt = ".bdb",
        AllExtensions = ".bdb, .b2k, .$br",
        ChmFiles = ["CSI_OAPI_Documentation.chm", "CSI_OAPI_Bridge_Modeler.chm"],
        DesignKinds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["concrete"] = new("DesignConcrete", "StartDesign", "Concrete Design"),
            ["steel"] = new("DesignSteel", "StartDesign", "Steel Design"),
            ["concrete_shell"] = new("DesignConcreteShell", "StartDesign", "Shell Design")
        },
        ExtraResultAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["base_react_centroid"] = "BaseReactWithCentroid",
            ["section_cut_analysis"] = "SectionCutAnalysis",
            ["section_cut_design"] = "SectionCutDesign",
            ["link_force"] = "LinkForce",
            ["link_deformation"] = "LinkDeformation"
        },
        SelftestPaths =
        [
            "FrameObj.AddByCoord", "DatabaseTables.GetTableForDisplayArray", "DatabaseTables.ApplyEditedTables",
            "Analyze.GetCaseStatus", "Results.BaseReact", "Results.ModalPeriod",
            "Results.BridgeSuperCutForces", "DesignConcrete.StartDesign", "DesignSteel.StartDesign",
            "DesignConcreteShell.StartDesign", "BridgeDesign.GetCodeSuper",
            "BridgeModeler_1.NewBridgeModel", "BridgeModeler_1.BridgeObject.GetNameList",
            "BridgeModeler_1.BridgeObject.Update", "BridgeModeler_1.LayoutLine.GetNameList",
            "LoadCases.Moving.SetLoads", "LoadPatterns.AutoWindBridge.GetAASHTO2020", "File.Save"
        ]
    };

    public static readonly ProductConfig SAP2000 = new()
    {
        Key = "sap2000",
        DisplayName = "SAP2000",
        ProgId = "CSI.SAP2000.API.SapObject",
        DllName = "SAP2000v1.dll",
        Namespace = "SAP2000v1",
        FolderPrefix = "SAP2000",
        ProcessName = "SAP2000",
        EnvVar = "SAP2000_DIR",
        FileExt = ".sdb",
        AllExtensions = ".sdb, .s2k, .$2k",
        ChmFiles = ["CSI_OAPI_Documentation.chm"],
        DesignKinds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["concrete"] = new("DesignConcrete", "StartDesign", "Concrete Design"),
            ["steel"] = new("DesignSteel", "StartDesign", "Steel Design"),
            ["cold_formed"] = new("DesignColdFormed", "StartDesign", "Cold Formed"),
            ["aluminum"] = new("DesignAluminum", "StartDesign", "Aluminum Design")
        },
        ExtraResultAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["base_react_centroid"] = "BaseReactWithCentroid",
            ["section_cut_analysis"] = "SectionCutAnalysis",
            ["section_cut_design"] = "SectionCutDesign",
            ["link_force"] = "LinkForce",
            ["link_deformation"] = "LinkDeformation"
        },
        SelftestPaths =
        [
            "FrameObj.AddByCoord", "DatabaseTables.GetTableForDisplayArray", "DatabaseTables.ApplyEditedTables",
            "Analyze.GetCaseStatus", "Results.BaseReact", "Results.ModalPeriod",
            "DesignConcrete.StartDesign", "DesignSteel.StartDesign",
            "DesignColdFormed.StartDesign", "DesignAluminum.StartDesign", "File.Save"
        ]
    };

    public static readonly ProductConfig ETABS = new()
    {
        Key = "etabs",
        DisplayName = "ETABS",
        ProgId = "CSI.ETABS.API.ETABSObject",
        DllName = "ETABSv1.dll",
        Namespace = "ETABSv1",
        FolderPrefix = "ETABS",
        ProcessName = "ETABS",
        EnvVar = "ETABS_DIR",
        FileExt = ".edb",
        AllExtensions = ".edb, .e2k, .$et",
        ChmFiles = ["CSI API ETABS v1.chm"],
        DesignKinds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["concrete"] = new("DesignConcrete", "StartDesign", "Concrete Frame Design"),
            ["steel"] = new("DesignSteel", "StartDesign", "Steel Frame Design"),
            ["composite_beam"] = new("DesignCompositeBeam", "StartDesign", "Composite Beam"),
            ["composite_column"] = new("DesignCompositeColumn", "StartDesign", "Composite Column"),
            ["concrete_slab"] = new("DesignConcreteSlab", "StartSlabDesign", "Slab Design"),
            ["concrete_shell"] = new("DesignConcreteShell", "StartDesign", "Shell Design")
        },
        ExtraResultAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["story_drifts"] = "StoryDrifts",
            ["joint_drifts"] = "JointDrifts",
            ["pier_force"] = "PierForce",
            ["spandrel_force"] = "SpandrelForce",
            ["base_react_centroid"] = "BaseReactWithCentroid"
        },
        SelftestPaths =
        [
            "FrameObj.AddByCoord", "DatabaseTables.GetTableForDisplayArray", "DatabaseTables.ApplyEditedTables",
            "Analyze.GetCaseStatus", "Results.StoryDrifts", "Results.PierForce",
            "Story.GetStories_2", "DesignConcrete.StartDesign", "DesignSteel.StartDesign",
            "DesignConcreteSlab.StartSlabDesign", "DesignCompositeBeam.StartDesign", "File.Save"
        ]
    };

    public static readonly ProductConfig[] All = [CSiBridge, SAP2000, ETABS];

    public static ProductConfig Resolve(string name) => name.Trim().ToLowerInvariant() switch
    {
        "csibridge" or "bridge" => CSiBridge,
        "sap2000" or "sap" => SAP2000,
        "etabs" => ETABS,
        _ => throw new ArgumentException($"Unknown product '{name}'. Supported: csibridge, sap2000, etabs")
    };
}
