using System.Collections;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Csix.Transport;

namespace CSiBridge.Mcp;

public sealed record MethodLookup(string[] CanonicalParts, MethodInfo Method, string InterfaceName);

public sealed record InvokeResult(string Function, object? Ret, Dictionary<string, object?> Outputs);

public sealed class PluginInstanceInfo
{
    public string? Product { get; set; }
    public int Pid { get; set; }
    public string PipeName { get; set; } = "";
    public string Token { get; set; } = "";
    public DateTimeOffset? ExpiresUtc { get; set; }
    public string? ProtocolVersion { get; set; }
    public string? PluginVersion { get; set; }
    public string StartedAtUtc { get; set; } = "";
}

/// <summary>
/// Prefers the selected product's in-process plugin when attaching,
/// and transparently falls back to out-of-process COM on a dedicated STA thread.
/// </summary>
public sealed class CsiBridgeCom : IDisposable
{
    public const string CsiBaseDir = @"C:\Program Files\Computers and Structures";

    public ProductConfig ProductCfg { get; private set; }
    public bool UnifiedMode { get; }
    public string Product => ProductCfg.DisplayName;
    public string ProgId => ProductCfg.ProgId;
    public string FileExt => ProductCfg.FileExt;
    public string[] ChmFiles => ProductCfg.ChmFiles;

    public static readonly Dictionary<string, int> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["lb_in_F"] = 1, ["lb_ft_F"] = 2,
        ["kip_in_F"] = 3, ["kip_ft_F"] = 4,
        ["kN_mm_C"] = 5, ["kN_m_C"] = 6,
        ["kgf_mm_C"] = 7, ["kgf_m_C"] = 8,
        ["N_mm_C"] = 9, ["N_m_C"] = 10,
        ["Ton_mm_C"] = 11, ["Ton_m_C"] = 12,
        ["kN_cm_C"] = 13, ["kgf_cm_C"] = 14,
        ["N_cm_C"] = 15, ["Ton_cm_C"] = 16
    };

    public static readonly Dictionary<int, string> UnitsByCode = new()
    {
        [1] = "lb_in_F", [2] = "lb_ft_F",
        [3] = "kip_in_F", [4] = "kip_ft_F",
        [5] = "kN_mm_C", [6] = "kN_m_C",
        [7] = "kgf_mm_C", [8] = "kgf_m_C",
        [9] = "N_mm_C", [10] = "N_m_C",
        [11] = "Ton_mm_C", [12] = "Ton_m_C",
        [13] = "kN_cm_C", [14] = "kgf_cm_C",
        [15] = "N_cm_C", [16] = "Ton_cm_C"
    };

    public StaExecutor Sta { get; } = new();
    public string InstallDir { get; private set; } = "";
    public string? InitError { get; private set; }
    public bool IsAvailable => InitError is null && ApiAssembly is not null;

    public Assembly? ApiAssembly { get; private set; }
    public Type? SapModelType { get; private set; }
    public Type? OapiType { get; private set; }
    public Type? HelperClassType { get; private set; }
    public Type? HelperIfaceType { get; private set; }

    private sealed record RuntimeBundle(string InstallDir, string? InitError, Assembly? ApiAssembly,
        Type? SapModelType, Type? OapiType, Type? HelperClassType, Type? HelperIfaceType);
    private readonly Dictionary<string, RuntimeBundle> _runtimes = new(StringComparer.OrdinalIgnoreCase);

    internal CsiBridgeCom(ProductConfig product, object offlineModel)
    {
        ProductCfg = product;
        _model = offlineModel;
        SapModelType = offlineModel.GetType();
        ApiAssembly = SapModelType.Assembly;
    }

    private object? _helper;
    private object? _program;
    private object? _model;
    private bool _startedHere;
    private RegistrationGuard? _registration;
    private int? _pid;
    private PluginInstanceInfo? _activePlugin;
    private NamedPipeClientStream? _pipeClient;
    private PipeFrames? _pipeReader;
    private StreamWriter? _pipeWriter;
    private long _modelRevision = 1;
    private Dictionary<string, string>? _classPaths;
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _tableFieldsCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions PipeJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public CsiBridgeCom(ProductConfig? product = null, bool unifiedMode = false)
    {
        UnifiedMode = unifiedMode;
        ProductCfg = product ?? ProductConfig.CSiBridge;
        LoadRuntime(ProductCfg);
    }

    private void LoadRuntime(ProductConfig cfg)
    {
        if (!_runtimes.TryGetValue(cfg.Key, out var bundle))
        {
            string dir = "";
            string? err = null;
            Assembly? asm = null;
            Type? sapModel = null, oapi = null, helperCls = null, helperIf = null;
            try
            {
                dir = FindInstallDir(cfg);
                var dllPath = Path.Combine(dir, cfg.DllName);
                if (!File.Exists(dllPath))
                    throw new CsiError($"{cfg.DllName} not found in {dir}");

                asm = Assembly.LoadFrom(dllPath);
                var ns = cfg.Namespace;
                sapModel = asm.GetType($"{ns}.cSapModel")
                    ?? throw new CsiError($"{ns}.cSapModel type not found");
                oapi = asm.GetType($"{ns}.cOAPI")
                    ?? throw new CsiError($"{ns}.cOAPI type not found");
                helperCls = asm.GetType($"{ns}.Helper")
                    ?? throw new CsiError($"{ns}.Helper type not found");
                helperIf = asm.GetType($"{ns}.cHelper")
                    ?? throw new CsiError($"{ns}.cHelper type not found");
            }
            catch (Exception ex)
            {
                err = ex.Message;
                Console.Error.WriteLine($"[warn] {cfg.DisplayName} initialization deferred: {ex.Message}");
            }
            bundle = new RuntimeBundle(dir, err, asm, sapModel, oapi, helperCls, helperIf);
            _runtimes[cfg.Key] = bundle;
        }
        ProductCfg = cfg;
        InstallDir = bundle.InstallDir;
        InitError = bundle.InitError;
        ApiAssembly = bundle.ApiAssembly;
        SapModelType = bundle.SapModelType;
        OapiType = bundle.OapiType;
        HelperClassType = bundle.HelperClassType;
        HelperIfaceType = bundle.HelperIfaceType;
        _productBuild = null;
        _classPaths = null;
        _tableFieldsCache.Clear();
    }

    internal void SwitchProduct(ProductConfig target, bool disconnectIfConnected = false)
    {
        if (target.Key == ProductCfg.Key) return;
        if (!UnifiedMode)
            throw new CsiError($"This gateway is pinned to {Product}; start with --product all to switch products.");
        if (IsConnected)
        {
            if (!disconnectIfConnected)
                throw new CsiError($"Disconnect from {Product} before switching to {target.DisplayName} (or pass rebind=true).");
            Disconnect(false);
        }
        ReleaseComObjectSafe(ref _helper);
        LoadRuntime(target);
        ResetModelSession();
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable)
            throw new CsiError($"{ProductCfg.DisplayName} is not available: {InitError ?? $"{ProductCfg.DllName} not loaded"}");
    }

    private static string FindInstallDir(ProductConfig cfg)
    {
        var forced = Environment.GetEnvironmentVariable(cfg.EnvVar)?.Trim();
        if (!string.IsNullOrEmpty(forced) && Directory.Exists(forced))
            return forced;

        if (!Directory.Exists(CsiBaseDir))
            throw new CsiError($"No {cfg.DisplayName} installation found in {CsiBaseDir}; set {cfg.EnvVar}.");

        var found = new List<(int Version, string Dir)>();
        foreach (var d in Directory.GetDirectories(CsiBaseDir, cfg.FolderPrefix + " *"))
        {
            var m = Regex.Match(d, @" (\d+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var ver))
                found.Add((ver, d));
        }

        if (found.Count == 0)
            throw new CsiError($"No {cfg.DisplayName} installation found in {CsiBaseDir}; set {cfg.EnvVar}.");

        return found.OrderByDescending(x => x.Version).First().Dir;
    }

    public List<PluginInstanceInfo> DiscoverPluginInstances() => DiscoverPluginInstances(ProductCfg);

    internal static List<PluginInstanceInfo> DiscoverPluginInstances(ProductConfig product, string? root = null)
    {
        var list = new List<PluginInstanceInfo>();
        var dir = PluginEndpoint.DirectoryFor(product.Key, root);
        if (!Directory.Exists(dir)) return list;

        foreach (var f in Directory.EnumerateFiles(dir, $"{product.Key}-*.json"))
        {
            try
            {
                var info = JsonSerializer.Deserialize<PluginInstanceInfo>(File.ReadAllText(f), PipeJsonOpts);
                // Only pre-existing CSiBridge plugins omit the product field.
                if (info is null || info.ExpiresUtc <= DateTimeOffset.UtcNow || info.ProtocolVersion is not (null or "1.0") || info.Pid <= 0 || string.IsNullOrWhiteSpace(info.Token) ||
                    (info.Product != product.Key && !(product.IsBridge && info.Product is null)) ||
                    info.PipeName != PluginEndpoint.PipeName(product.Key, info.Pid) ||
                    Path.GetFileName(f) != PluginEndpoint.FileName(product.Key, info.Pid)) continue;
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(info.Pid);
                    if (!p.HasExited)
                        list.Add(info);
                }
                catch (ArgumentException)
                {
                    // Stale discovery file from exited process
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
        return list;
    }

    public object GetHelper()
    {
        EnsureAvailable();
        if (_helper is null)
        {
            _helper = Activator.CreateInstance(HelperClassType!)
                ?? throw new CsiError($"Failed to instantiate {ProductCfg.Namespace}.Helper");
        }
        return _helper;
    }

    public double? GetOapiVersion()
    {
        if (!IsAvailable || HelperIfaceType is null) return null;
        var h = GetHelper();
        var m = HelperIfaceType!.GetMethod("GetOAPIVersionNumber")!;
        return Convert.ToDouble(m.Invoke(h, null));
    }

    private object RequireModel()
    {
        if (_model is null)
            throw new CsiError($"Call connect before using {Product}");
        return _model;
    }

    public bool IsConnected => _activePlugin is not null || _model is not null;
    public string TransportMode => _activePlugin is not null ? "in-process-pipe" : (_model is not null ? "out-of-proc-com" : "disconnected");
    internal Guid ModelSession { get; private set; } = Guid.NewGuid();
    internal void ResetModelSession()
    {
        _etabsModelPath = null;
        ModelSession = Guid.NewGuid();
        SavedAnalysis = null;
        AnalyzedRevision = null;
        BumpModelRevision();
    }

    internal BridgeEvidence.Receipt? SavedAnalysis { get; set; }
    internal ResultCache Results { get; } = new();
    internal bool HiddenHere { get; private set; }
    private string? _productBuild;
    internal string? ProductBuild => _productBuild ??= InstallDir is { Length: > 0 } dir &&
        Path.Combine(dir, ProductCfg.ProcessName + ".exe") is var exe && File.Exists(exe)
            ? System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion : null;
    internal long? AnalyzedRevision { get; set; }
    private long _successTicks;
    internal DateTimeOffset? LastSuccess => Interlocked.Read(ref _successTicks) is long ticks && ticks > 0
        ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    public long ModelRevision => Interlocked.Read(ref _modelRevision);

    internal void MarkUncertain()
    {
        Interlocked.Increment(ref _modelRevision);
    }

    public long BumpModelRevision()
    {
        _tableFieldsCache.Clear();
        Results.Clear();
        return Interlocked.Increment(ref _modelRevision);
    }

    public Dictionary<string, object?> BuildProvenance()
    {
        var st = Status();
        return new Dictionary<string, object?>
        {
            ["model_file"] = st.GetValueOrDefault("model_file"),
            ["model_session"] = ModelSession,
            ["pid"] = st.GetValueOrDefault("pid"),
            ["model_revision"] = ModelRevision,
            ["product"] = ProductCfg.Key,
            ["analysis_revision"] = AnalyzedRevision,
            ["changed_since_analysis"] = AnalyzedRevision.HasValue ? ModelRevision != AnalyzedRevision : null,
            ["program_version"] = st.GetValueOrDefault("program_version"),
            ["present_units"] = st.GetValueOrDefault("present_units"),
            ["model_locked"] = st.GetValueOrDefault("model_locked"),
            ["transport"] = TransportMode,
            ["extracted_at_utc"] = DateTimeOffset.UtcNow.ToString("O")
        };
    }

    public void InvalidateMetadataCache() => BumpModelRevision();

    public bool TryGetCachedTableFields(string tableKey, out List<Dictionary<string, object?>> fields) =>
        _tableFieldsCache.TryGetValue(tableKey, out fields!);

    public void SetCachedTableFields(string tableKey, List<Dictionary<string, object?>> fields) =>
        _tableFieldsCache[tableKey] = fields;

    public bool IsModelLocked()
    {
        if (!IsConnected) return false;
        return Convert.ToBoolean(Invoke("GetModelIsLocked").Ret ?? false);
    }

    public string? GetPresentUnitsName()
    {
        if (!IsConnected) return null;
        var code = Convert.ToInt32(Invoke("GetPresentUnits").Ret ?? 0, CultureInfo.InvariantCulture);
        return UnitsByCode.GetValueOrDefault(code);
    }

    public void RequireModelUnlocked(string operation)
    {
        if (IsModelLocked())
            throw new CsiError(
                $"Model is locked (has analysis results). Call set_model_locked(locked=false) before {operation}.",
                CsiErrorCode.MODEL_LOCKED);
    }

    private static IEnumerable<PropertyInfo> AllProperties(Type iface)
    {
        foreach (var p in iface.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            yield return p;
        foreach (var parent in iface.GetInterfaces())
            foreach (var p in parent.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                yield return p;
    }

    private static IEnumerable<MethodInfo> AllMethods(Type iface)
    {
        foreach (var m in iface.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            if (!m.IsSpecialName) yield return m;
        foreach (var parent in iface.GetInterfaces())
            foreach (var m in parent.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (!m.IsSpecialName) yield return m;
    }

    public MethodLookup FindMethod(string path)
    {
        EnsureAvailable();
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0] is "SapObject" or "EtabsObject" or "ETABSObject" or "CSiBridgeObject")
            parts.RemoveAt(0);
        if (parts.Count > 0 && parts[0].Equals("SapModel", StringComparison.OrdinalIgnoreCase))
            parts.RemoveAt(0);
        if (parts.Count == 0)
            throw new CsiError("Empty API path", CsiErrorCode.INVALID_ARGUMENT);

        var iface = SapModelType!;
        var canon = new List<string>();

        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (i < parts.Count - 1)
            {
                var prop = AllProperties(iface)
                    .FirstOrDefault(p => p.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (prop is null)
                    throw new CsiError($"{iface.Name} has no sub-object property {part}", CsiErrorCode.API_UNSUPPORTED);
                if (!prop.PropertyType.IsInterface)
                    throw new CsiError($"{part} is not an interface object, cannot go deeper");
                canon.Add(prop.Name);
                iface = prop.PropertyType;
            }
            else
            {
                var method = AllMethods(iface)
                    .FirstOrDefault(m => m.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (method is null)
                    throw new CsiError($"{iface.Name} has no method {part}", CsiErrorCode.API_UNSUPPORTED);
                canon.Add(method.Name);
                return new MethodLookup(canon.ToArray(), method, iface.Name);
            }
        }

        throw new CsiError("Unreachable");
    }

    public Dictionary<string, string> ClassPaths()
    {
        if (_classPaths is not null)
            return _classPaths;

        EnsureAvailable();
        var found = new Dictionary<string, string>(StringComparer.Ordinal) { [SapModelType!.Name] = "" };
        var queue = new Queue<(Type Iface, string Prefix)>();
        queue.Enqueue((SapModelType, ""));

        while (queue.Count > 0)
        {
            var (iface, prefix) = queue.Dequeue();
            foreach (var prop in AllProperties(iface))
            {
                var nxt = prop.PropertyType;
                if (!nxt.IsInterface || found.ContainsKey(nxt.Name))
                    continue;
                var p = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                found[nxt.Name] = p;
                queue.Enqueue((nxt, p));
            }
        }

        _classPaths = found;
        return found;
    }

    public static List<Dictionary<string, object?>> Describe(MethodInfo method)
    {
        var list = new List<Dictionary<string, object?>>();
        foreach (var p in method.GetParameters())
        {
            var elemType = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
            var dir = p.IsOut ? "out" : (p.ParameterType.IsByRef ? "in/out" : "in");
            var entry = new Dictionary<string, object?>
            {
                ["name"] = p.Name,
                ["direction"] = dir,
                ["type"] = FriendlyTypeName(elemType)
            };
            if (p.IsOptional && p.HasDefaultValue)
                entry["default"] = Plain(p.DefaultValue);
            if (elemType.IsEnum)
                entry["enum_values"] = Enum.GetNames(elemType);
            list.Add(entry);
        }
        return list;
    }

    private static string FriendlyTypeName(Type t)
    {
        if (t.IsArray) return FriendlyTypeName(t.GetElementType()!) + "[]";
        if (t == typeof(string)) return "string";
        if (t == typeof(double)) return "double";
        if (t == typeof(int)) return "int";
        if (t == typeof(bool)) return "bool";
        return t.Name;
    }

    private static object? Placeholder(Type t)
    {
        if (t.IsArray) return Array.CreateInstance(t.GetElementType()!, 0);
        if (t == typeof(string)) return "";
        if (t == typeof(bool)) return false;
        if (t == typeof(double)) return 0.0;
        if (t == typeof(int)) return 0;
        if (t.IsEnum) return Enum.ToObject(t, 0);
        return t.IsValueType ? Activator.CreateInstance(t) : null;
    }

    internal static object? ConvertArg(object? val, Type targetType)
    {
        if (targetType.IsByRef)
            targetType = targetType.GetElementType()!;

        if (val is null)
            return Placeholder(targetType);

        if (val is JsonNode jn)
            return ConvertJsonNode(jn, targetType);

        if (targetType.IsInstanceOfType(val))
            return val;

        if (targetType.IsEnum)
        {
            if (val is string s)
                return Enum.Parse(targetType, s, ignoreCase: true);
            return Enum.ToObject(targetType, Convert.ToInt32(val, CultureInfo.InvariantCulture));
        }

        if (targetType.IsArray && val is IEnumerable seq && val is not string)
        {
            var elemType = targetType.GetElementType()!;
            var items = new List<object?>();
            foreach (var item in seq)
                items.Add(ConvertArg(item, elemType));
            var arr = Array.CreateInstance(elemType, items.Count);
            for (int i = 0; i < items.Count; i++)
                arr.SetValue(items[i], i);
            return arr;
        }

        if (targetType == typeof(string)) return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
        if (targetType == typeof(double)) return Convert.ToDouble(val, CultureInfo.InvariantCulture);
        if (targetType == typeof(int)) return Convert.ToInt32(val, CultureInfo.InvariantCulture);
        if (targetType == typeof(long)) return Convert.ToInt64(val, CultureInfo.InvariantCulture);
        if (targetType == typeof(short)) return Convert.ToInt16(val, CultureInfo.InvariantCulture);
        if (targetType == typeof(bool)) return Convert.ToBoolean(val, CultureInfo.InvariantCulture);

        return Convert.ChangeType(val, targetType, CultureInfo.InvariantCulture);
    }

    private static object? ConvertJsonNode(JsonNode node, Type targetType)
    {
        if (targetType.IsByRef)
            targetType = targetType.GetElementType()!;

        if (targetType.IsArray)
        {
            var elemType = targetType.GetElementType()!;
            if (node is JsonArray ja)
            {
                var arr = Array.CreateInstance(elemType, ja.Count);
                for (int i = 0; i < ja.Count; i++)
                    arr.SetValue(ja[i] is null ? Placeholder(elemType) : ConvertJsonNode(ja[i]!, elemType), i);
                return arr;
            }
            var single = Array.CreateInstance(elemType, 1);
            single.SetValue(ConvertJsonNode(node, elemType), 0);
            return single;
        }

        if (targetType.IsEnum)
        {
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue<int>(out var intVal))
                    return Enum.ToObject(targetType, intVal);
                if (jv.TryGetValue<string>(out var strVal))
                    return Enum.Parse(targetType, strVal, ignoreCase: true);
            }
            throw new CsiError($"Cannot convert {node.ToJsonString()} to enum {targetType.Name}");
        }

        if (targetType == typeof(string))
            return node is JsonValue sv && sv.TryGetValue<string>(out var s) ? s : node.ToString();
        if (targetType == typeof(double))
            return node.GetValue<double>();
        if (targetType == typeof(int))
            return node.GetValue<int>();
        if (targetType == typeof(long))
            return node.GetValue<long>();
        if (targetType == typeof(short))
            return node.GetValue<short>();
        if (targetType == typeof(bool))
            return node.GetValue<bool>();

        return node.Deserialize(targetType);
    }

    public static object? Plain(object? value)
    {
        if (value is null || value is DBNull) return null;
        if (value is string or bool or int or long or double or float or short) return value;
        if (value is Enum e) return Convert.ToInt32(e, CultureInfo.InvariantCulture);
        if (value is Array arr)
        {
            var list = new List<object?>(arr.Length);
            foreach (var item in arr)
                list.Add(Plain(item));
            return list;
        }
        return value.ToString();
    }

    private void ClosePersistentPipe()
    {
        try { _pipeWriter?.Dispose(); } catch { }
        try { _pipeClient?.Dispose(); } catch { }
        _pipeWriter = null;
        _pipeReader = null;
        _pipeClient = null;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle handle, out uint pid);

    private void EnsurePersistentPipe(PluginInstanceInfo plugin)
    {
        if (_pipeClient is { IsConnected: true } && _pipeReader is not null && _pipeWriter is not null)
            return;

        ClosePersistentPipe();
        var client = new NamedPipeClientStream(".", plugin.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _pipeClient = client;
        client.ConnectAsync(5000, StaExecutor.Token).GetAwaiter().GetResult();
        if (plugin.Pid > 0 && (!GetNamedPipeServerProcessId(client.SafePipeHandle, out var actual) || actual != plugin.Pid))
            throw new CsiError("Unexpected pipe server PID", CsiErrorCode.CONNECTION_LOST);
        _pipeReader = new PipeFrames(client);
        _pipeWriter = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    }

    internal InvokeResult InvokeViaPluginPipe(PluginInstanceInfo plugin, string path, object? args)
    {
        var req = new JsonObject
        {
            ["protocolVersion"] = "1.0",
            ["product"] = ProductCfg.Key,
            ["requestId"] = Guid.NewGuid().ToString("N"),
            ["token"] = plugin.Token,
            ["op"] = "invoke",
            ["path"] = path,
            ["args"] = args is JsonNode jn ? jn.DeepClone() : JsonSerializer.SerializeToNode(args)
        };
        var reqLine = req.ToJsonString();
        if (Encoding.UTF8.GetByteCount(reqLine) + 1 > PipeFrames.RequestLimit)
            throw new ArgumentException("Plugin request exceeds 2 MiB");

        string? line;
        var token = StaExecutor.Token;
        try
        {
            EnsurePersistentPipe(plugin);
            _pipeWriter!.WriteLineAsync(reqLine.AsMemory(), token).GetAwaiter().GetResult();
            line = _pipeReader!.ReadAsync(PipeFrames.ResponseLimit, token).GetAwaiter().GetResult();
            if (line is null) ClosePersistentPipe();
        }
        catch
        {
            // A lost response doesn't mean the plugin didn't execute the request.
            _pipeClient?.Dispose();
            ClosePersistentPipe();
            throw;
        }

        if (line is null)
            throw new CsiError($"In-process {Product} plugin closed the pipe unexpectedly", CsiErrorCode.CONNECTION_LOST);

        var resp = JsonNode.Parse(line) as JsonObject ?? throw new CsiError($"Invalid response from {Product} plugin");

        if (resp["ok"]?.GetValue<bool>() != true)
            throw new CsiError(resp["error"]?.GetValue<string>() ?? "Unknown plugin error");

        var responseProduct = resp["product"]?.GetValue<string>();
        if ((responseProduct != ProductCfg.Key && !(ProductCfg.IsBridge && responseProduct is null && plugin.Product is null)) ||
            resp["requestId"]?.GetValue<string>() != req["requestId"]!.GetValue<string>())
        {
            ClosePersistentPipe();
            throw new CsiError("Plugin response does not match the requested product or request ID");
        }

        var fn = resp["function"]?.GetValue<string>() ?? path;
        var ret = ConvertJsonResultValue(resp["ret"]);
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (resp["outputs"] is JsonObject outObj)
        {
            foreach (var kv in outObj)
                outputs[kv.Key] = ConvertJsonResultValue(kv.Value);
        }

        Interlocked.Exchange(ref _successTicks, DateTime.UtcNow.Ticks);
        return new InvokeResult(fn, ret, outputs);
    }

    private static object? ConvertJsonResultValue(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var b)) return b;
            if (jv.TryGetValue<int>(out var i)) return i;
            if (jv.TryGetValue<long>(out var l)) return l;
            if (jv.TryGetValue<double>(out var d)) return d;
            if (jv.TryGetValue<string>(out var s)) return s;
            return jv.ToString();
        }
        if (node is JsonArray ja)
            return ja.Select(ConvertJsonResultValue).ToList();
        if (node is JsonObject jo)
            return jo.ToDictionary(kv => kv.Key, kv => ConvertJsonResultValue(kv.Value));
        return node.ToString();
    }

    internal static object?[] Bind(string path, MethodInfo method, object? args)
    {
        var parameters = method.GetParameters();
        var values = new object?[parameters.Length];

        if (args is JsonObject supplied && supplied.Any(kv => kv.Value == null && !parameters.Any(p => p.ParameterType.IsByRef && string.Equals(p.Name, kv.Key, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("Null input parameter");
        if (args is JsonArray jArr)
        {
            if (jArr.Count > parameters.Length)
                throw new CsiError("Too many positional arguments", CsiErrorCode.INVALID_ARGUMENT);
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i < jArr.Count && jArr[i] is not null)
                    values[i] = ConvertJsonNode(jArr[i]!, parameters[i].ParameterType);
                else if (parameters[i].ParameterType.IsByRef)
                    values[i] = Placeholder(parameters[i].ParameterType.GetElementType()!);
                else if (parameters[i].IsOptional)
                    values[i] = parameters[i].DefaultValue;
                else
                    throw new CsiError($"{path} needs parameter {parameters[i].Name}");
            }
        }
        else if (args is object?[] posArr)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i < posArr.Length)
                    values[i] = ConvertArg(posArr[i], parameters[i].ParameterType);
                else if (parameters[i].ParameterType.IsByRef)
                    values[i] = Placeholder(parameters[i].ParameterType.GetElementType()!);
                else if (parameters[i].IsOptional)
                    values[i] = parameters[i].DefaultValue;
                else
                    throw new CsiError($"{path} needs parameter {parameters[i].Name}");
            }
        }
        else
        {
            var given = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (args is JsonObject jObj)
            {
                foreach (var kv in jObj)
                    if (!given.TryAdd(kv.Key, kv.Value))
                        throw new CsiError("Duplicate parameter", CsiErrorCode.INVALID_ARGUMENT);
            }
            else if (args is IDictionary<string, object?> dict)
            {
                foreach (var kv in dict)
                    given[kv.Key] = kv.Value;
            }

            var known = parameters.Select(p => p.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = given.Keys.Where(k => !known.Contains(k)).ToList();
            if (unknown.Count > 0)
                throw new CsiError($"{path} has no parameter(s) [{string.Join(", ", unknown)}], expected [{string.Join(", ", parameters.Select(p => p.Name))}]");

            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (given.TryGetValue(p.Name!, out var val))
                    values[i] = ConvertArg(val, p.ParameterType);
                else if (p.ParameterType.IsByRef)
                    values[i] = Placeholder(p.ParameterType.GetElementType()!);
                else if (p.IsOptional)
                    values[i] = p.DefaultValue;
                else
                    throw new CsiError($"{path} needs parameter {p.Name}");
            }
        }

        return values;
    }

    public InvokeResult Invoke(string path, object? args = null)
    {
        StaExecutor.Token.ThrowIfCancellationRequested();
        if (path.EndsWith("ApplicationExit", StringComparison.OrdinalIgnoreCase))
            throw new CsiError("ApplicationExit is refused, use disconnect instead");

        if (_activePlugin is not null)
            return InvokeViaPluginPipe(_activePlugin, path, args);

        var lookup = FindMethod(path);
        var parts = lookup.CanonicalParts;

        object obj = RequireModel();
        var iface = SapModelType!;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var prop = AllProperties(iface).First(p => p.Name == parts[i]);
            obj = prop.GetValue(obj)
                ?? throw new CsiError($"Property {parts[i]} returned null");
            iface = prop.PropertyType;
        }

        var method = lookup.Method;
        var parameters = method.GetParameters();
        var values = Bind(path, method, args);

        object? rawRet;
        try
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            rawRet = method.Invoke(obj, values);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new CsiError($"{string.Join('.', parts)} failed: {tie.InnerException.Message}");
        }

        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType.IsByRef)
                outputs[parameters[i].Name!] = Plain(values[i]);
        }

        Interlocked.Exchange(ref _successTicks, DateTime.UtcNow.Ticks);
        return new InvokeResult(
            string.Join('.', parts),
            method.ReturnType == typeof(void) ? null : Plain(rawRet),
            outputs);
    }

    public InvokeResult Checked(string path, object? args = null)
    {
        // CSiBridge 27 and ETABS 22 treat an explicit filename as Save As even for the active EDB.
        // That clears the lock, finished cases and .Y_ sidecar. Keep new files and
        // intentional Save As operations on the normal explicit path.
        bool inPlace = (ProductCfg.IsEtabs || ProductCfg.IsBridge) && path == "File.Save" &&
            args is Dictionary<string, object?> save && save.GetValueOrDefault("FileName") is string destination &&
            Path.IsPathFullyQualified(destination) && destination.EndsWith(FileExt, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(destination) &&
            string.Equals(destination, ModelFile(), StringComparison.OrdinalIgnoreCase);
        var result = Invoke(path, inPlace ? new object?[] { "" } : args);
        if (result.Ret is int code && code != 0)
            throw new CsiError($"{result.Function} returned {code} (nonzero means failure)");
        if (ProductCfg.IsEtabs && path is "File.OpenFile" or "File.Save" &&
            args is Dictionary<string, object?> input && input.GetValueOrDefault("FileName") is string file)
            _etabsModelPath = string.Equals(Path.GetExtension(file), ".edb", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(file) : null;
        return result;
    }

    public Dictionary<string, object?> Connect(string mode = "attach", int? pid = null, string? programPath = null, bool visible = true, string units = "kN_m_C")
    {
        StaExecutor.Token.ThrowIfCancellationRequested();
        if (IsConnected)
            Disconnect(false);

        return RouteConnection(mode, pid, DiscoverPluginInstances, TryAttachPlugin,
            AttachCom, () => StartCom(programPath, visible, units));
    }

    // Only probe hosts during attachment. Never replay an API call on another transport.
    internal static T RouteConnection<T>(string mode, int? pid,
        Func<List<PluginInstanceInfo>> discover, Func<PluginInstanceInfo, T?> tryPlugin,
        Func<int?, T> attachCom, Func<T> startCom) where T : class
    {
        if (mode == "start") return startCom();
        if (mode != "attach") throw new CsiError("mode must be attach or start");
        foreach (var plugin in discover())
        {
            if (pid.HasValue && plugin.Pid != pid.Value) continue;
            StaExecutor.Token.ThrowIfCancellationRequested();
            if (tryPlugin(plugin) is T connected) return connected;
        }
        StaExecutor.Token.ThrowIfCancellationRequested();
        return attachCom(pid);
    }

    private Dictionary<string, object?>? TryAttachPlugin(PluginInstanceInfo plugin)
    {
        _activePlugin = plugin;
        _pid = plugin.Pid;
        _startedHere = false;
        HiddenHere = false;
        try
        {
            InvalidateMetadataCache();
            return Status(); // Includes GetVersion and model status over this pipe.
        }
        catch
        {
            ClosePersistentPipe();
            _activePlugin = null;
            _pid = null;
            StaExecutor.Token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private Dictionary<string, object?> AttachCom(int? pid)
    {
        var h = GetHelper();
        object? obj;
        if (pid.HasValue)
        {
            var m = HelperIfaceType!.GetMethod("GetObjectProcess")
                ?? throw new CsiError($"GetObjectProcess is not supported by this {Product} version");
            obj = m.Invoke(h, [ProgId, pid.Value]);
        }
        else
        {
            var m = HelperIfaceType!.GetMethod("GetObject")!;
            obj = m.Invoke(h, [ProgId]);
        }

        if (obj is null)
            throw new CsiError($"No running {Product} instance found to attach to");

        var sapModelProp = OapiType!.GetProperty("SapModel")!;
        _program = obj;
        _model = sapModelProp.GetValue(obj) ?? throw new CsiError("SapModel is null");
        _startedHere = false;
        HiddenHere = false;
        _pid = pid;
        InvalidateMetadataCache();
        return Status();
    }

    private Dictionary<string, object?> StartCom(string? programPath, bool visible, string units)
    {
        if (!Units.TryGetValue(units, out var unitCode))
            throw new CsiError($"Unknown units {units}");

        var registration = RegistrationGuard.Capture(ProductCfg);
        var h = GetHelper();
        object? obj;
        if (!string.IsNullOrWhiteSpace(programPath))
        {
            var m = HelperIfaceType!.GetMethod("CreateObject")!;
            obj = m.Invoke(h, [programPath]);
        }
        else
        {
            var m = HelperIfaceType!.GetMethod("CreateObjectProgID")!;
            obj = m.Invoke(h, [ProgId]);
        }

        if (obj is null)
            throw new CsiError($"Failed to create {Product} COM object");

        var startMethod = OapiType!.GetMethod("ApplicationStart")!;
        StaExecutor.Token.ThrowIfCancellationRequested();
        var startParams = startMethod.GetParameters();
        object? retObj;
        if (startParams.Length == 3)
        {
            var unitEnum = ConvertArg(unitCode, startParams[0].ParameterType);
            retObj = startMethod.Invoke(obj, [unitEnum, visible, ""]);
        }
        else
        {
            retObj = startMethod.Invoke(obj, null);
            if (!visible)
                OapiType.GetMethod("Hide")?.Invoke(obj, null);
        }

        var ret = Convert.ToInt32(retObj, CultureInfo.InvariantCulture);
        if (ret != 0)
            throw new CsiError($"ApplicationStart returned {ret} (license or startup problem?)");

        var sapModelProp = OapiType.GetProperty("SapModel")!;
        _program = obj;
        _model = sapModelProp.GetValue(obj) ?? throw new CsiError("SapModel is null");
        _registration = registration;
        _startedHere = true;
        HiddenHere = !visible;
        _pid = null;
        // ETABS exposes a parameterless ApplicationStart. Apply the requested
        // display units explicitly when the startup signature lacks them.
        if (startParams.Length == 0)
            Checked("SetPresentUnits", new object?[] { unitCode });
        InvalidateMetadataCache();
        return Status();
    }

    public Dictionary<string, object?> Disconnect(bool closeApp = false)
    {
        StaExecutor.Token.ThrowIfCancellationRequested();
        bool closed = false;
        if (_program is not null && closeApp)
        {
            if (!_startedHere)
                throw new CsiError("This instance was attached, not started here : close it from the GUI");
            var result = OapiType!.GetMethod("ApplicationExit")!.Invoke(_program, [false]);
            if (result is int code && code != 0) throw new CsiError($"ApplicationExit returned {code}");
            closed = true;
        }
        else if (_activePlugin is not null && closeApp)
        {
            throw new CsiError($"Cannot close an attached in-process {Product} session from the gateway");
        }

        ClosePersistentPipe();
        ReleaseComObjectSafe(ref _model);
        ReleaseComObjectSafe(ref _program);
        _activePlugin = null;
        _startedHere = false;
        HiddenHere = false;
        _pid = null;
        ResetModelSession();
        var registration = _registration;
        _registration = null;

        return new Dictionary<string, object?>
        {
            ["plugin_registration"] = closed ? registration?.Restore() : null,
            ["disconnected"] = true,
            ["application_closed"] = closed
        };
    }

    private static void ReleaseComObjectSafe(ref object? obj)
    {
        if (obj is null) return;
        try
        {
            if (OperatingSystem.IsWindows() && Marshal.IsComObject(obj))
                Marshal.FinalReleaseComObject(obj);
        }
        catch { }
        finally
        {
            obj = null;
        }
    }

    private string? _etabsModelPath;

    // ETABS 22 sometimes reports its text sidecar after File.Save. Only accept an
    // exact sibling of an EDB successfully saved/opened by this gateway session.
    internal static string ResolveEtabsPath(string reported, string? expected) =>
        expected != null && File.Exists(expected) &&
        (string.Equals(expected, reported, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(Path.ChangeExtension(expected, ".$et"), reported, StringComparison.OrdinalIgnoreCase))
            ? expected : reported;

    // Some CSI products report a display label before the first save.
    // Keep the raw API response intact but never treat the label as a checkpoint path.
    internal string? ModelFile() => Invoke("GetModelFilename").Ret switch
    {
        "(Untitled)" => "",
        null when ProductCfg.IsEtabs => "",
        string file when ProductCfg.IsEtabs => ResolveEtabsPath(file, _etabsModelPath),
        string path => path,
        _ => throw new CsiError("Cannot determine current model path", CsiErrorCode.MODEL_CHANGED)
    };

    public Dictionary<string, object?> Status()
    {
        var info = new Dictionary<string, object?>
        {
            ["product"] = Product,
            ["install_dir"] = InstallDir,
            ["available"] = IsAvailable,
            ["init_error"] = InitError,
            ["connected"] = IsConnected,
            ["model_revision"] = ModelRevision,
            ["transport"] = TransportMode,
            ["oapi_version"] = GetOapiVersion(),
            ["plugin_instances_detected"] = HelperIfaceType == null ? 0 : DiscoverPluginInstances().Count
        };

        if (!IsConnected)
            return info;

        var verOut = Invoke("GetVersion").Outputs;
        var fileRet = ModelFile();
        var presUnits = Convert.ToInt32(Invoke("GetPresentUnits").Ret ?? 0, CultureInfo.InvariantCulture);
        var dbUnits = Convert.ToInt32(Invoke("GetDatabaseUnits").Ret ?? 0, CultureInfo.InvariantCulture);
        var locked = Convert.ToBoolean(Invoke("GetModelIsLocked").Ret ?? false);

        info["started_here"] = _startedHere;
        info["pid"] = _pid;
        if (_activePlugin is not null) info["plugin_version"] = _activePlugin.PluginVersion ?? "unknown";
        info["program_version"] = verOut.GetValueOrDefault("Version");
        info["model_file"] = fileRet;
        info["present_units"] = UnitsByCode.GetValueOrDefault(presUnits);
        info["database_units"] = UnitsByCode.GetValueOrDefault(dbUnits);
        info["model_locked"] = locked;
        return info;
    }

    public void Dispose()
    {
        try
        {
            Sta.RunAsync(() =>
            {
                Disconnect(false);
                ReleaseComObjectSafe(ref _helper);
                return 0;
            }).Wait(TimeSpan.FromSeconds(3));
        }
        catch { }
        Sta.Dispose();
    }

    public static object? Pick(Dictionary<string, object?> outputs, params string[] needles)
    {
        foreach (var (k, v) in outputs)
        {
            if (needles.All(n => k.Contains(n, StringComparison.OrdinalIgnoreCase)))
                return v;
        }
        return null;
    }

    public static string? CountKey(Dictionary<string, object?> outputs)
    {
        foreach (var (k, v) in outputs)
        {
            if (k.StartsWith("number", StringComparison.OrdinalIgnoreCase) && v is int)
                return k;
        }
        return null;
    }

    // CSI materializes arrays. Project one row at a time for paging and CSV.
    private sealed class RowView(int count, Func<int, Dictionary<string, object?>> at)
        : IReadOnlyList<Dictionary<string, object?>>
    {
        public int Count => count;
        public Dictionary<string, object?> this[int i] => i >= 0 && i < count ? at(i) : throw new ArgumentOutOfRangeException(nameof(i));
        public IEnumerator<Dictionary<string, object?>> GetEnumerator()
        {
            for (int i=0;i<count;i++) yield return at(i);
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static List<Dictionary<string, object?>> RowsFromFlat(List<string> fields, List<object?> data, int count) =>
        ViewFromFlat(fields,data,count).ToList();

    internal static IReadOnlyList<Dictionary<string, object?>> ViewFromFlat(List<string> fields, List<object?> data, int count)
    {
        if (count < 0 || (count > 0 && fields.Count == 0) || (long)count * fields.Count != data.Count)
            throw new CsiError("Table dimensions disagree with record count", CsiErrorCode.VERIFICATION_FAILED);
        int width = fields.Count;
        return new RowView(count, i =>
        {
            var row = new Dictionary<string, object?>(width, StringComparer.Ordinal);
            for (int j = 0; j < width; j++)
            {
                int idx = i * width + j;
                row[fields[j]] = idx < data.Count ? data[idx] : "";
            }
            return row;
        });
    }

    public static List<Dictionary<string, object?>> RowsFromColumns(Dictionary<string, object?> outputs, string? countKey) =>
        ViewFromColumns(outputs,countKey).ToList();

    internal static IReadOnlyList<Dictionary<string, object?>> ViewFromColumns(Dictionary<string, object?> outputs, string? countKey)
    {
        int n = countKey is not null && outputs.TryGetValue(countKey, out var cv) && cv is int ci ? ci : 0;
        var cols = new Dictionary<string, List<object?>>(StringComparer.Ordinal);
        foreach (var (k, v) in outputs)
        {
            if (v is not List<object?> list) continue;
            if (list.Count != n || list.Any(x => x is double d && !double.IsFinite(d)))
                throw new CsiError($"Invalid dimensions or non-finite results in {k}", CsiErrorCode.VERIFICATION_FAILED);
            cols[k] = list;
        }

        if (n < 0 || n > 0 && cols.Count == 0)
            throw new CsiError("Missing result columns", CsiErrorCode.VERIFICATION_FAILED);
        return new RowView(n, i =>
        {
            var row = new Dictionary<string, object?>(cols.Count, StringComparer.Ordinal);
            foreach (var (k, list) in cols)
                row[k] = list[i];
            return row;
        });
    }
}
