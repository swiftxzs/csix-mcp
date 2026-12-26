using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace CSiBridge.Mcp;

internal enum Access { Metadata, Read, Write, Execute, Destructive, Replace, Managed }

internal static class Capabilities
{
    private static readonly Dictionary<(string, string, string), Access> Registry = Load();

    private static Dictionary<(string, string, string), Access> Load()
    {
        var assembly = typeof(Capabilities).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream("CSiBridge.Mcp.Capabilities.txt")!);
        var map = new Dictionary<(string, string, string), Access>();
        while (reader.ReadLine() is string line)
        {
            var parts = line.Split(' ');
            var role = Enum.Parse<Access>(parts[2]);
            foreach (var method in parts.Skip(3))
                map.Add((parts[0], parts[1], method), role);
        }
        return map;
    }

    internal static Access Lookup(string product, string type, string method) =>
        Registry.GetValueOrDefault((product, type, method), Access.Managed);

    internal static (MethodLookup Method, Access Role) Inspect(CsiBridgeCom com, JsonObject args)
    {
        var path = (string?)args["path"] ?? throw new ArgumentException("Missing path");
        var lookup = com.FindMethod(path);
        if (args["args"] is not (null or JsonObject or JsonArray))
            throw new ArgumentException("Use named or positional API arguments");
        if (args.ContainsKey("args"))
            CsiBridgeCom.Bind(path, lookup.Method, args["args"]);
        return (lookup, Lookup(com.ProductCfg.Namespace, lookup.InterfaceName, lookup.Method.Name));
    }
}

internal sealed class Engineering(McpServer server, CsiBridgeCom com, TargetSafety safety)
{
    private readonly string session = Guid.NewGuid().ToString("N");
    internal string Product => com.ProductCfg.Key;

    internal Access Classify(McpToolDef tool, JsonObject a) => tool.Name switch
    {
        "call_api" => Capabilities.Inspect(com, a).Role,
        "run_analysis" or "run_design" or "run_bridge_design_batches" or "start_bridge_design_job" or "resume_bridge_design_job" or "cancel_bridge_design_job" => Access.Execute,
        "new_blank_model" or "new_bridge_model" or "open_model" => Access.Replace,
        "manage_checkpoints" when (string?)a["action"] == "restore" => Access.Replace,
        "manage_checkpoints" when (string?)a["action"] == "list" => Access.Read,
        "manage_checkpoints" or "delete_baked_tool" or "cleanup_bridge_design_job" => Access.Destructive,
        "disconnect" when (bool?)a["close_app"] == true => Access.Replace,
        "connect" when (string?)a["mode"] == "start" => Access.Write,
        "bridge_design_codes" when !a.Any(p => p.Key.EndsWith("_code")) => Access.Read,
        "update_bridge_object" when ((int?)a["action"] ?? 1) != 1 => Access.Destructive,
        "edit_table" when (string?)a["mode"] == "replace" => Access.Destructive,
        "set_model_locked" when (bool?)a["locked"] == false => Access.Destructive,
        "search_api" or "api_doc" or "list_manuals" or "inspect_api" => Access.Metadata,
        _ => tool.ReadOnly ? Access.Read : Access.Write
    };

    internal Access Authorize(McpToolDef tool, JsonObject a, bool planning = false)
    {
        if (tool.Name == "verify_analysis") Verification.ValidateVerification(a);
        if (tool.Name == "run_analysis") Verification.ValidateCases(a);
        if (tool.Name is "open_model" or "save_model")
        {
            // The gateway and the CSI process can have different working directories.
            var path = (string?)a["path"];
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new ArgumentException("Specify a full model file path");
            var extension = Path.GetExtension(path);
            if (tool.Name == "save_model")
            {
                if (!extension.Equals(com.ProductCfg.FileExt, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Save to a {com.ProductCfg.FileExt} model file");
                if (!planning && (!Directory.Exists(Path.GetDirectoryName(path)) || Directory.Exists(path)))
                    throw new ArgumentException("Select a model file in an existing folder");
            }
            else if (!com.ProductCfg.AllExtensions.Split(',', StringSplitOptions.TrimEntries)
                         .Contains(extension, StringComparer.OrdinalIgnoreCase) || !planning && !File.Exists(path))
                throw new ArgumentException($"Select an existing model file ({com.ProductCfg.AllExtensions})");
        }
        if (tool.Name == "new_blank_model" && a["grid"] is JsonObject grid)
        {
            var method = com.FindMethod("File.NewGridOnly").Method;
            var values = CsiBridgeCom.Bind("File.NewGridOnly", method, grid);
            if (!com.ProductCfg.IsEtabs || values.Any(v => !double.IsFinite(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)) || Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) <= 0))
                throw new ArgumentException("Grid dimensions must be positive for ETABS");
        }
        if (tool.Name == "new_bridge_model" &&
            (a["span_lengths"] is JsonArray spans && (spans.Count == 0 || spans.Any(x => (double)x! <= 0)) ||
            (int?)a["section_type"] is < 2 or > 16 || !CsiBridgeCom.Units.ContainsKey((string?)a["units"] ?? "kN_m_C")))
            throw new ArgumentException("Check span lengths, section type and units");
        if (tool.Name == "update_bridge_object" &&
            ((int?)a["action"] is < 1 or > 4 || (int?)a["model_type"] is < 1 or > 3 ||
             a.Any(kv => (kv.Key.EndsWith("_length") || kv.Key == "submesh_size") && (double)kv.Value! <= 0)))
            throw new ArgumentException("Invalid bridge action, model type or mesh size");
        if (tool.Name == "set_units" && !CsiBridgeCom.Units.ContainsKey((string)a["units"]!))
            throw new ArgumentException("Unknown units");
        var level = Classify(tool, a);
        if (level == Access.Managed || (int)level > server.Options.MaxRisk ||
            (level > Access.Read && server.Options.ReadOnlyMode))
            throw new CsiError("Operation outside configured permissions or restricted to a dedicated tool.", CsiErrorCode.PERMISSION_DENIED);
        if (tool.Name == "call_api" && level == Access.Execute && Capabilities.Inspect(com, a).Method.Method.Name == "RunAnalysis")
            throw new CsiError("Use run_analysis for case verification", CsiErrorCode.PERMISSION_DENIED);
        if (tool.Name == "call_api" && !a.ContainsKey("args"))
        {
            var method = Capabilities.Inspect(com, a).Method.Method;
            CsiBridgeCom.Bind(method.Name, method, a["args"]);
        }
        if (!planning && level >= Access.Execute &&
            (bool?)a[level == Access.Execute ? "confirm_execution" : "confirm_destructive"] != true)
            throw new CsiError(level == Access.Execute ? "Explicit confirm_execution required" : "Explicit confirm_destructive required", CsiErrorCode.PERMISSION_DENIED);
        return level;
    }

    internal static void CheckExpected(JsonObject state, JsonObject expected)
    {
        foreach (var (key, value) in expected)
            if (!state.ContainsKey(key) || !JsonNode.DeepEquals(state[key], value))
                throw new CsiError($"Read-back differs for {key}", CsiErrorCode.VERIFICATION_FAILED);
    }

    private JsonObject State()
    {
        var st = com.BuildProvenance();
        st.Remove("extracted_at_utc");
        foreach (var part in new[] { "PointObj", "FrameObj", "AreaObj" })
        {
            try { st[part] = com.Invoke(part + ".Count").Ret; }
            catch when (!StaExecutor.Token.IsCancellationRequested) { st[part] = null; }
        }
        return JsonSerializer.SerializeToNode(st)!.AsObject();
    }

    internal async Task<object?> Execute(McpToolDef tool, JsonObject a)
    {
        var role = Authorize(tool, a);
        string name = tool.Name;
        if (role <= Access.Read || name is "batch_execute" or "run_baked_tool" or "record_change"
            or "cancel_bridge_design_job" or "cleanup_bridge_design_job" or "select_objects" or "accept_bake_suggestion" or "save_baked_tool" or "delete_baked_tool" or "connect" or "save_checkpoint"
            || name == "manage_checkpoints" && role != Access.Replace)
            return await tool.Handler(a);

        var before = await com.Sta.RunAsync(State);
        var model = (string?)before["model_file"];
        var op = (string?)a["operation_id"] ?? Guid.NewGuid().ToString("N");
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(a)));
        var method = name == "call_api" ? (string?)a["path"] : name;
        CheckpointMeta? checkpoint = null;
        JsonObject? after = null;
        object Audit(string status) => new { operation_id = op, session, product = Product, method,
            arguments_sha256 = digest, status, before, after, checkpoint = checkpoint?.Id,
            recovery = checkpoint == null ? "none" : "manual", atomic = false };
        void Record(string status) => safety.RecordChange("gateway", $"{name} {status}", model,
            details: JsonSerializer.Serialize(Audit(status)));

        await com.Sta.RunAsync(() =>
        {
            if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
            safety.RequireWriteTarget(model, (int?)before["pid"]);
            if (a["expected_revision"] is JsonNode revision && (long)revision != com.ModelRevision ||
                a["expected_model"] is JsonNode target && !string.Equals(model, (string?)target, StringComparison.OrdinalIgnoreCase))
                throw new CsiError("Target or revision changed", CsiErrorCode.MODEL_CHANGED);
            if (before["present_units"] == null || a["expected_units"] is JsonNode u && !JsonNode.DeepEquals(u, before["present_units"]))
                throw new CsiError("Unknown or unexpected units", CsiErrorCode.UNIT_MISMATCH);
            if (role is Access.Write or Access.Destructive && name is not ("save_model" or "set_units" or "set_model_locked"))
                com.RequireModelUnlocked(name);
            if (role == Access.Execute)
            {
                if (string.IsNullOrWhiteSpace(model) || !File.Exists(model))
                    throw new ArgumentException("Save the model before execution");
                if (com.ProductCfg.IsBridge && Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges").Count > 0)
                    throw new CsiError("Resolve pending bridge updates first", CsiErrorCode.VERIFICATION_FAILED);
            }
            if (name == "save_model" && File.Exists((string?)a["path"]) && !string.Equals(model, (string?)a["path"], StringComparison.OrdinalIgnoreCase))
                throw new CsiError("Choose an unused Save As path", CsiErrorCode.PERMISSION_DENIED);
            if (role == Access.Replace && (string.IsNullOrWhiteSpace(model)
                    ? (string?)a["confirm_model"] != "UNSAVED"
                    : !string.Equals((string?)a["confirm_model"], model, StringComparison.OrdinalIgnoreCase)))
                throw new CsiError("confirm_model must match the active path or UNSAVED", CsiErrorCode.PERMISSION_DENIED);
            return true;
        });

        Record("started");
        try
        {
            if (role >= Access.Destructive || (bool?)a["checkpoint_before"] == true ||
                role == Access.Write && name is not ("set_units" or "save_model" or "set_model_locked") && !string.IsNullOrWhiteSpace(model))
            {
                if (role == Access.Replace && string.IsNullOrWhiteSpace(model))
                {
                    if (name is not ("new_blank_model" or "new_bridge_model" or "open_model") ||
                        new[] { "PointObj", "FrameObj", "AreaObj" }.Any(k => (int?)before[k] != 0))
                        throw new CsiError("Save the current model before replacement", CsiErrorCode.RECOVERY_FAILED);
                }
                else checkpoint = await com.Sta.RunAsync(() =>
                {
                    if (!string.Equals(model, (string?)com.ModelFile(), StringComparison.OrdinalIgnoreCase))
                        throw new CsiError("Target changed before checkpoint", CsiErrorCode.MODEL_CHANGED);
                    bool save = role >= Access.Destructive || (bool?)a["checkpoint_before"] == true;
                    if (name == "disconnect" && role == Access.Replace && a["preserve_job_id"] is JsonNode jobId)
                    {
                        if (!com.ProductCfg.IsBridge || !com.IsModelLocked() || model == null)
                            throw new CsiError("Preserving a job requires a locked CSiBridge model.", CsiErrorCode.RECOVERY_FAILED);
                        BridgeJob.VerifySource(jobId.GetValue<string>(), model);
                        save = false;
                    }
                    if (save && model != null && File.Exists(model)) safety.CopyCheckpoint(model, "disk_before_" + name);
                    return safety.SaveCheckpoint(com, "before_" + name, save);
                });
            }
            await com.Sta.RunAsync(() =>
            {
                if (!string.Equals(model, (string?)com.ModelFile(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals((string?)before["present_units"], com.GetPresentUnitsName(), StringComparison.OrdinalIgnoreCase))
                    throw new CsiError("Target or units changed before execution", CsiErrorCode.MODEL_CHANGED);
                return true;
            });
            // An open, restore or initialization can replace a model even when the
            // filename stays the same, and even if a later operation fails.
            if (role == Access.Replace && name != "disconnect")
                await com.Sta.RunAsync(() => { com.ResetModelSession(); return true; });
            var result = await tool.Handler(a);
            after = await com.Sta.RunAsync(() =>
            {
                if (name is not ("run_bridge_design_batches" or "start_bridge_design_job" or "resume_bridge_design_job") && (long?)before["model_revision"] == com.ModelRevision)
                {
                    // A completed SAP design changes design output while retaining the locked analysis.
                    bool preserve = com.AnalyzedRevision == com.ModelRevision &&
                        (name == "save_model" && string.Equals(model, (string?)a["path"], StringComparison.OrdinalIgnoreCase) ||
                         name == "run_design" && com.ProductCfg.IsSap2000 && (bool?)before["model_locked"] == true &&
                         string.Equals(model, com.ModelFile(), StringComparison.OrdinalIgnoreCase)) && com.IsModelLocked();
                    com.BumpModelRevision();
                    if (preserve) com.AnalyzedRevision = com.ModelRevision;
                }
                var state = State();
                after = state;
                if (name is "new_blank_model" or "new_bridge_model" &&
                    !string.Equals((string?)state["present_units"], (string?)a["units"] ?? "kN_m_C", StringComparison.OrdinalIgnoreCase))
                    throw new CsiError("New model unit mismatch", CsiErrorCode.UNIT_MISMATCH);
                if (name == "new_bridge_model" && Names(com, "BridgeModeler_1.BridgeObject.GetNameList").Count == 0)
                    throw new CsiError("No bridge object after creation", CsiErrorCode.VERIFICATION_FAILED);
                if (name == "set_units" && !string.Equals((string?)state["present_units"], (string?)a["units"], StringComparison.OrdinalIgnoreCase))
                    throw new CsiError("Unit read-back failed", CsiErrorCode.VERIFICATION_FAILED);
                if (name == "update_bridge_object" && ((int?)a["action"] ?? 1) == 1 &&
                    Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges").Contains((string)a["name"]!))
                    throw new CsiError("Bridge update still pending", CsiErrorCode.VERIFICATION_FAILED);
                if (name == "bridge_design_codes" && result is Dictionary<string, object?> codes)
                    foreach (var (key, value) in a.Where(p => p.Key.EndsWith("_code")))
                        if (!Equals((string?)value, codes.GetValueOrDefault(key)))
                            throw new CsiError("Design code read-back failed", CsiErrorCode.VERIFICATION_FAILED);
                if (name == "set_model_locked") CheckExpected(state, new() { ["model_locked"] = a["locked"]?.DeepClone() });
                if (name is "open_model" or "save_model" && (string?)a["path"] is { Length: > 0 } path &&
                    !string.Equals(Path.GetFullPath(path), (string?)state["model_file"], StringComparison.OrdinalIgnoreCase))
                    throw new CsiError("Unexpected model path", CsiErrorCode.VERIFICATION_FAILED);
                if (name is not ("save_model" or "disconnect") && role != Access.Replace && !string.Equals(model, (string?)state["model_file"], StringComparison.OrdinalIgnoreCase))
                    throw new CsiError("Model changed during operation", CsiErrorCode.MODEL_CHANGED);
                if (a["expect_after"] is JsonObject expected) CheckExpected(state, expected);
                if (safety.Pin.VerifiedForWrite && (role == Access.Replace || name == "save_model") && name != "disconnect")
                {
                    if ((int?)state["pid"] != (int?)before["pid"])
                        throw new CsiError("Application PID changed", CsiErrorCode.MODEL_CHANGED);
                    safety.UpdatePinFromStatus(new() { ["model_file"] = (string?)state["model_file"] }, (int?)state["pid"]);
                }
                return state;
            });
            Record("observed");
            if (result is Dictionary<string, object?> map) map["change"] = Audit("observed");
            return result;
        }
        catch
        {
            com.MarkUncertain();
            Record("unverified");
            throw;
        }
    }

    internal static List<string> Names(CsiBridgeCom com, string path)
    {
        var outputs = com.Checked(path).Outputs;
        var names = outputs.Values.OfType<List<object?>>().FirstOrDefault();
        // CSiBridge 27 reports one blank placeholder for zero pending changes.
        if (path == "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges" &&
            CsiBridgeCom.Pick(outputs, "number") is 0 && names is [null or ""]) return [];
        if (CsiBridgeCom.Pick(outputs, "number") is int count && count != (names?.Count ?? 0))
            throw new CsiError($"Name count mismatch for {path}", CsiErrorCode.VERIFICATION_FAILED);
        if (names == null && !outputs.Values.OfType<int>().Contains(0))
            throw new CsiError("Name list unavailable", CsiErrorCode.VERIFICATION_FAILED);
        return names?.Select(v => v?.ToString() ?? "").ToList() ?? [];
    }
}
