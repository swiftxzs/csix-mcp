using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSiBridge.Plugin;

/// <summary>
/// In-process reflection invoker operating directly on CSiBridge's live cSapModel object
/// on the CSiBridge UI thread (zero cross-process COM marshaling).
/// </summary>
internal static class InProcessInvoker
{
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

    public static JsonObject Invoke(object sapModel, Type sapModelType, string path, JsonNode? argsNode)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0] is "SapObject" or "CSiBridgeObject") parts.RemoveAt(0);
        if (parts.Count > 0 && parts[0].Equals("SapModel", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
        if (parts.Count == 0) throw new InvalidOperationException("Empty API path");
        if (parts[^1].Equals("ApplicationExit", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ApplicationExit is refused from the in-process plugin");

        object obj = sapModel;
        Type iface = sapModelType;
        var canon = new List<string>();

        for (int i = 0; i < parts.Count - 1; i++)
        {
            var prop = AllProperties(iface).FirstOrDefault(p => p.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"{iface.Name} has no property {parts[i]}");
            obj = prop.GetValue(obj) ?? throw new InvalidOperationException($"Property {prop.Name} returned null");
            iface = prop.PropertyType;
            canon.Add(prop.Name);
        }

        var method = AllMethods(iface).FirstOrDefault(m => m.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"{iface.Name} has no method {parts[^1]}");
        canon.Add(method.Name);

        var parameters = method.GetParameters();
        var values = new object?[parameters.Length];

        if (argsNode is JsonArray jArr)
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
                    throw new InvalidOperationException($"{path} needs parameter {parameters[i].Name}");
            }
        }
        else
        {
            var given = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            if (argsNode is JsonObject jObj)
                foreach (var kv in jObj) given[kv.Key] = kv.Value;

            for (int i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (given.TryGetValue(p.Name!, out var val) && val is not null)
                    values[i] = ConvertJsonNode(val, p.ParameterType);
                else if (p.ParameterType.IsByRef)
                    values[i] = Placeholder(p.ParameterType.GetElementType()!);
                else if (p.IsOptional)
                    values[i] = p.DefaultValue;
                else
                    throw new InvalidOperationException($"{path} needs parameter {p.Name}");
            }
        }

        object? rawRet;
        try
        {
            rawRet = method.Invoke(obj, values);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new InvalidOperationException($"{string.Join('.', canon)} failed: {tie.InnerException.Message}");
        }

        var outputs = new JsonObject();
        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType.IsByRef)
                outputs[parameters[i].Name!] = ToJsonNode(values[i]);
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["function"] = string.Join('.', canon),
            ["ret"] = method.ReturnType == typeof(void) ? null : ToJsonNode(rawRet),
            ["outputs"] = outputs
        };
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

    private static object? ConvertJsonNode(JsonNode node, Type targetType)
    {
        if (targetType.IsByRef) targetType = targetType.GetElementType()!;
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
        if (targetType.IsEnum && node is JsonValue jv)
        {
            if (jv.TryGetValue<int>(out var iv)) return Enum.ToObject(targetType, iv);
            if (jv.TryGetValue<string>(out var sv)) return Enum.Parse(targetType, sv, ignoreCase: true);
        }
        if (targetType == typeof(string)) return node is JsonValue s && s.TryGetValue<string>(out var str) ? str : node.ToString();
        if (targetType == typeof(double)) return node.GetValue<double>();
        if (targetType == typeof(int)) return node.GetValue<int>();
        if (targetType == typeof(long)) return node.GetValue<long>();
        if (targetType == typeof(short)) return node.GetValue<short>();
        if (targetType == typeof(bool)) return node.GetValue<bool>();
        return node.Deserialize(targetType);
    }

    private static JsonNode? ToJsonNode(object? val)
    {
        if (val is null || val is DBNull) return null;
        if (val is string s) return JsonValue.Create(s);
        if (val is bool b) return JsonValue.Create(b);
        if (val is int i) return JsonValue.Create(i);
        if (val is long l) return JsonValue.Create(l);
        if (val is double d) return JsonValue.Create(d);
        if (val is float f) return JsonValue.Create((double)f);
        if (val is short sh) return JsonValue.Create((int)sh);
        if (val is Enum e) return JsonValue.Create(Convert.ToInt32(e));
        if (val is Array arr)
        {
            var ja = new JsonArray();
            foreach (var item in arr) ja.Add(ToJsonNode(item));
            return ja;
        }
        return JsonValue.Create(val.ToString());
    }
}
