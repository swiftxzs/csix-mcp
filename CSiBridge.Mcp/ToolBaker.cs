using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CSiBridge.Mcp;

public sealed class BakedStep
{
    public string Tool { get; set; } = "call_api";
    public JsonObject Args { get; set; } = new();
    public bool ContinueOnError { get; set; } = false;
}

public sealed class BakedToolDef
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Parameters { get; set; } = [];
    public List<BakedStep> Steps { get; set; } = [];
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>
/// rvt-mcp-inspired ToolBaker: save, list, delete, and replay parameterized multi-step CSiBridge workflows.
/// </summary>
public sealed class ToolBaker
{
    private readonly string _dir;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public ToolBaker()
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _dir = Path.Combine(localApp, "csibridge-mcp-cs", "baked-tools");
    }

    private string FileFor(string name)
    {
        var safe = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(safe))
            throw new CsiError("Invalid baked tool name");
        return Path.Combine(_dir, safe + ".json");
    }

    public BakedToolDef Save(string name, string description, List<string> parameters, List<BakedStep> steps)
    {
        if (steps.Count == 0)
            throw new CsiError("A baked tool must contain at least one step");

        Directory.CreateDirectory(_dir);
        var def = new BakedToolDef
        {
            Name = name,
            Description = description,
            Parameters = parameters,
            Steps = steps,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        File.WriteAllText(FileFor(name), JsonSerializer.Serialize(def, JsonOpts), new UTF8Encoding(false));
        return def;
    }

    public List<BakedToolDef> List()
    {
        if (!Directory.Exists(_dir))
            return [];

        var list = new List<BakedToolDef>();
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var def = JsonSerializer.Deserialize<BakedToolDef>(File.ReadAllText(f), JsonOpts);
                if (def is not null) list.Add(def);
            }
            catch { }
        }
        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public BakedToolDef Get(string name)
    {
        var path = FileFor(name);
        if (!File.Exists(path))
            throw new CsiError($"Baked tool '{name}' not found");
        return JsonSerializer.Deserialize<BakedToolDef>(File.ReadAllText(path), JsonOpts)
            ?? throw new CsiError($"Baked tool '{name}' could not be parsed");
    }

    public bool Delete(string name)
    {
        var path = FileFor(name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public async Task<Dictionary<string, object?>> RunAsync(McpServer server, string name, JsonObject? paramValues)
    {
        var def = Get(name);
        var values = paramValues ?? new JsonObject();

        var stepResults = new List<Dictionary<string, object?>>();
        int succeeded = 0;

        for (int i = 0; i < def.Steps.Count; i++)
        {
            var step = def.Steps[i];
            var resolvedArgs = (JsonObject)Interpolate(step.Args.DeepClone(), values)!;

            try
            {
                var output = await server.InvokeToolInternalAsync(step.Tool, resolvedArgs);
                succeeded++;
                stepResults.Add(new Dictionary<string, object?>
                {
                    ["step"] = i + 1,
                    ["tool"] = step.Tool,
                    ["ok"] = true,
                    ["result"] = output
                });
            }
            catch (Exception ex)
            {
                stepResults.Add(new Dictionary<string, object?>
                {
                    ["step"] = i + 1,
                    ["tool"] = step.Tool,
                    ["ok"] = false,
                    ["error"] = ex.Message
                });
                if (!step.ContinueOnError)
                    break;
            }
        }

        return new Dictionary<string, object?>
        {
            ["baked_tool"] = def.Name,
            ["steps_total"] = def.Steps.Count,
            ["steps_succeeded"] = succeeded,
            ["results"] = stepResults
        };
    }

    private static JsonNode? Interpolate(JsonNode? node, JsonObject values)
    {
        if (node is null) return null;

        if (node is JsonValue jv && jv.TryGetValue<string>(out var str))
        {
            // Exact single placeholder "{{param}}" preserves numeric/bool/array JSON type
            var exact = Regex.Match(str, @"^\{\{(\w+)\}\}$");
            if (exact.Success && values.TryGetPropertyValue(exact.Groups[1].Value, out var replacement))
                return replacement?.DeepClone();

            var replaced = Regex.Replace(str, @"\{\{(\w+)\}\}", m =>
            {
                var k = m.Groups[1].Value;
                return values.TryGetPropertyValue(k, out var v) && v is not null
                    ? (v is JsonValue vjv && vjv.TryGetValue<string>(out var vs) ? vs : v.ToJsonString())
                    : m.Value;
            });
            return JsonValue.Create(replaced);
        }

        if (node is JsonObject obj)
        {
            var copy = new JsonObject();
            foreach (var kv in obj)
                copy[kv.Key] = Interpolate(kv.Value, values);
            return copy;
        }

        if (node is JsonArray arr)
        {
            var copy = new JsonArray();
            foreach (var item in arr)
                copy.Add(Interpolate(item, values));
            return copy;
        }

        return node.DeepClone();
    }
}
