using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CSiBridge.Mcp;

public sealed class CsiError(string message) : Exception(message);

public sealed record MethodLookup(string[] CanonicalParts, MethodInfo Method, string InterfaceName);

public sealed record InvokeResult(string Function, object? Ret, Dictionary<string, object?> Outputs);

/// <summary>
/// C# COM + Reflection layer for CSiBridge1.dll.
/// All COM objects are created and invoked strictly on the single STA thread.
/// </summary>
public sealed class CsiBridgeCom
{
    public const string Product = "CSiBridge";
    public const string ProgId = "CSI.CSiBridge.API.SapObject";
    public const string FileExt = ".bdb";
    public const string CsiBaseDir = @"C:\Program Files\Computers and Structures";

    public static readonly string[] ChmFiles =
    [
        "CSI_OAPI_Documentation.chm",
        "CSI_OAPI_Bridge_Modeler.chm"
    ];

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
    public string InstallDir { get; }
    public Assembly ApiAssembly { get; }
    public Type SapModelType { get; }
    public Type OapiType { get; }
    public Type HelperClassType { get; }
    public Type HelperIfaceType { get; }

    private object? _helper;
    private object? _program;
    private object? _model;
    private bool _startedHere;
    private int? _pid;
    private Dictionary<string, string>? _classPaths;

    public CsiBridgeCom()
    {
        InstallDir = FindInstallDir();
        var dllPath = Path.Combine(InstallDir, "CSiBridge1.dll");
        if (!File.Exists(dllPath))
            throw new CsiError($"CSiBridge1.dll not found in {InstallDir}");

        ApiAssembly = Assembly.LoadFrom(dllPath);
        SapModelType = ApiAssembly.GetType("CSiBridge1.cSapModel")
            ?? throw new CsiError("CSiBridge1.cSapModel type not found");
        OapiType = ApiAssembly.GetType("CSiBridge1.cOAPI")
            ?? throw new CsiError("CSiBridge1.cOAPI type not found");
        HelperClassType = ApiAssembly.GetType("CSiBridge1.Helper")
            ?? throw new CsiError("CSiBridge1.Helper type not found");
        HelperIfaceType = ApiAssembly.GetType("CSiBridge1.cHelper")
            ?? throw new CsiError("CSiBridge1.cHelper type not found");
    }

    private static string FindInstallDir()
    {
        var forced = Environment.GetEnvironmentVariable("CSIBRIDGE_DIR")?.Trim();
        if (!string.IsNullOrEmpty(forced) && Directory.Exists(forced))
            return forced;

        if (!Directory.Exists(CsiBaseDir))
            throw new CsiError($"No CSiBridge installation found in {CsiBaseDir}; set CSIBRIDGE_DIR.");

        var found = new List<(int Version, string Dir)>();
        foreach (var d in Directory.GetDirectories(CsiBaseDir, "CSiBridge *"))
        {
            var m = Regex.Match(d, @" (\d+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var ver))
                found.Add((ver, d));
        }

        if (found.Count == 0)
            throw new CsiError($"No CSiBridge installation found in {CsiBaseDir}; set CSIBRIDGE_DIR.");

        return found.OrderByDescending(x => x.Version).First().Dir;
    }

    public object GetHelper()
    {
        if (_helper is null)
        {
            _helper = Activator.CreateInstance(HelperClassType)
                ?? throw new CsiError("Failed to instantiate CSiBridge1.Helper");
        }
        return _helper;
    }

    public double GetOapiVersion()
    {
        var h = GetHelper();
        var m = HelperIfaceType.GetMethod("GetOAPIVersionNumber")!;
        return Convert.ToDouble(m.Invoke(h, null));
    }

    private object RequireModel()
    {
        if (_model is null)
            throw new CsiError("Not connected to CSiBridge : call connect first");
        return _model;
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
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0] is "SapObject" or "EtabsObject" or "ETABSObject" or "CSiBridgeObject")
            parts.RemoveAt(0);
        if (parts.Count > 0 && parts[0].Equals("SapModel", StringComparison.OrdinalIgnoreCase))
            parts.RemoveAt(0);
        if (parts.Count == 0)
            throw new CsiError("Empty API path");

        var iface = SapModelType;
        var canon = new List<string>();

        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (i < parts.Count - 1)
            {
                var prop = AllProperties(iface)
                    .FirstOrDefault(p => p.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (prop is null)
                    throw new CsiError($"{iface.Name} has no sub-object property {part}");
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
                    throw new CsiError($"{iface.Name} has no method {part}");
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

        var found = new Dictionary<string, string>(StringComparer.Ordinal) { [SapModelType.Name] = "" };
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

    private static object? ConvertArg(object? val, Type targetType)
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
            return Enum.ToObject(targetType, Convert.ToInt32(val));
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

        if (targetType == typeof(string)) return Convert.ToString(val) ?? "";
        if (targetType == typeof(double)) return Convert.ToDouble(val);
        if (targetType == typeof(int)) return Convert.ToInt32(val);
        if (targetType == typeof(long)) return Convert.ToInt64(val);
        if (targetType == typeof(short)) return Convert.ToInt16(val);
        if (targetType == typeof(bool)) return Convert.ToBoolean(val);

        return Convert.ChangeType(val, targetType);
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
        if (value is Enum e) return Convert.ToInt32(e);
        if (value is Array arr)
        {
            var list = new List<object?>(arr.Length);
            foreach (var item in arr)
                list.Add(Plain(item));
            return list;
        }
        return value.ToString();
    }

    public InvokeResult Invoke(string path, object? args = null)
    {
        var lookup = FindMethod(path);
        var parts = lookup.CanonicalParts;

        if (parts[^1].Equals("ApplicationExit", StringComparison.OrdinalIgnoreCase))
            throw new CsiError("ApplicationExit is refused, use disconnect instead");

        object obj = RequireModel();
        var iface = SapModelType;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var prop = AllProperties(iface).First(p => p.Name == parts[i]);
            obj = prop.GetValue(obj)
                ?? throw new CsiError($"Property {parts[i]} returned null");
            iface = prop.PropertyType;
        }

        var method = lookup.Method;
        var parameters = method.GetParameters();
        var values = new object?[parameters.Length];

        if (args is JsonArray jArr)
        {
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
                    given[kv.Key] = kv.Value;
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

        object? rawRet;
        try
        {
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

        return new InvokeResult(
            string.Join('.', parts),
            method.ReturnType == typeof(void) ? null : Plain(rawRet),
            outputs);
    }

    public InvokeResult Checked(string path, object? args = null)
    {
        var result = Invoke(path, args);
        if (result.Ret is int code && code != 0)
            throw new CsiError($"{result.Function} returned {code} (nonzero means failure)");
        return result;
    }

    public Dictionary<string, object?> Connect(string mode = "attach", int? pid = null, string? programPath = null, bool visible = true, string units = "kN_m_C")
    {
        var h = GetHelper();
        if (_model is not null)
            Disconnect(false);

        object? obj;
        bool started;

        if (mode == "attach")
        {
            if (pid.HasValue)
            {
                var m = HelperIfaceType.GetMethod("GetObjectProcess")
                    ?? throw new CsiError("GetObjectProcess is not supported by this CSiBridge version");
                obj = m.Invoke(h, [ProgId, pid.Value]);
            }
            else
            {
                var m = HelperIfaceType.GetMethod("GetObject")!;
                obj = m.Invoke(h, [ProgId]);
            }

            if (obj is null)
                throw new CsiError("No running CSiBridge instance found to attach to");
            started = false;
        }
        else if (mode == "start")
        {
            if (!Units.TryGetValue(units, out var unitCode))
                throw new CsiError($"Unknown units {units}");

            if (!string.IsNullOrWhiteSpace(programPath))
            {
                var m = HelperIfaceType.GetMethod("CreateObject")!;
                obj = m.Invoke(h, [programPath]);
            }
            else
            {
                var m = HelperIfaceType.GetMethod("CreateObjectProgID")!;
                obj = m.Invoke(h, [ProgId]);
            }

            if (obj is null)
                throw new CsiError("Failed to create CSiBridge COM object");

            var startMethod = OapiType.GetMethod("ApplicationStart")!;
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

            var ret = Convert.ToInt32(retObj);
            if (ret != 0)
                throw new CsiError($"ApplicationStart returned {ret} (license or startup problem?)");
            started = true;
        }
        else
        {
            throw new CsiError("mode must be attach or start");
        }

        var sapModelProp = OapiType.GetProperty("SapModel")!;
        _program = obj;
        _model = sapModelProp.GetValue(obj) ?? throw new CsiError("SapModel is null");
        _startedHere = started;
        _pid = pid;

        return Status();
    }

    public Dictionary<string, object?> Disconnect(bool closeApp = false)
    {
        bool closed = false;
        if (_program is not null && closeApp)
        {
            if (!_startedHere)
                throw new CsiError("This instance was attached, not started here : close it from the GUI");
            OapiType.GetMethod("ApplicationExit")?.Invoke(_program, [false]);
            closed = true;
        }

        _program = null;
        _model = null;
        _startedHere = false;
        _pid = null;

        return new Dictionary<string, object?>
        {
            ["disconnected"] = true,
            ["application_closed"] = closed
        };
    }

    public Dictionary<string, object?> Status()
    {
        var info = new Dictionary<string, object?>
        {
            ["product"] = Product,
            ["install_dir"] = InstallDir,
            ["connected"] = _model is not null,
            ["oapi_version"] = GetOapiVersion()
        };

        if (_model is null)
            return info;

        var verOut = Invoke("GetVersion").Outputs;
        var fileRet = Invoke("GetModelFilename").Ret;
        var presUnits = Convert.ToInt32(Invoke("GetPresentUnits").Ret ?? 0);
        var dbUnits = Convert.ToInt32(Invoke("GetDatabaseUnits").Ret ?? 0);
        var locked = Convert.ToBoolean(Invoke("GetModelIsLocked").Ret ?? false);

        info["started_here"] = _startedHere;
        info["pid"] = _pid;
        info["program_version"] = verOut.GetValueOrDefault("Version");
        info["model_file"] = fileRet;
        info["present_units"] = UnitsByCode.GetValueOrDefault(presUnits);
        info["database_units"] = UnitsByCode.GetValueOrDefault(dbUnits);
        info["model_locked"] = locked;
        return info;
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

    public static List<Dictionary<string, object?>> RowsFromFlat(List<string> fields, List<object?> data, int count)
    {
        var rows = new List<Dictionary<string, object?>>(count);
        int width = fields.Count;
        for (int i = 0; i < count; i++)
        {
            var row = new Dictionary<string, object?>(width, StringComparer.Ordinal);
            for (int j = 0; j < width; j++)
            {
                int idx = i * width + j;
                row[fields[j]] = idx < data.Count ? data[idx] : "";
            }
            rows.Add(row);
        }
        return rows;
    }

    public static List<Dictionary<string, object?>> RowsFromColumns(Dictionary<string, object?> outputs, string? countKey)
    {
        int n = countKey is not null && outputs.TryGetValue(countKey, out var cv) && cv is int ci ? ci : 0;
        var cols = new Dictionary<string, List<object?>>(StringComparer.Ordinal);
        foreach (var (k, v) in outputs)
        {
            if (v is List<object?> list && list.Count == n)
                cols[k] = list;
        }

        var rows = new List<Dictionary<string, object?>>(n);
        for (int i = 0; i < n; i++)
        {
            var row = new Dictionary<string, object?>(cols.Count, StringComparer.Ordinal);
            foreach (var (k, list) in cols)
                row[k] = list[i];
            rows.Add(row);
        }
        return rows;
    }
}
