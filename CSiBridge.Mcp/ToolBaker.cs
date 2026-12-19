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
    public int SchemaVersion { get; set; } = 1;
    public string? Product { get; set; }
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

    internal ToolBaker(string directory) => _dir = directory;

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

    public BakedToolDef Save(string name, string description, List<string> parameters, List<BakedStep> steps, string? product = null)
    {
        if (!Regex.IsMatch(name, @"^[\w-]{1,100}$") || steps.Count > 100 ||
            parameters.Distinct().Count() != parameters.Count || parameters.Any(k => !Regex.IsMatch(k, @"^\w+$")))
            throw new ArgumentException("Invalid name, parameters or step count");
        if (steps.Count == 0)
            throw new CsiError("A baked tool must contain at least one step");

        Directory.CreateDirectory(_dir);
        var def = new BakedToolDef
        {
            Name = name,
            Product = product,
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

    internal sealed record Planned(string tool, Access risk, JsonObject args);
    internal static List<Planned> Plan(McpServer server, List<BakedStep> steps, bool preview)
    {
        if (steps.Count is < 1 or > 100) throw new ArgumentException("Use 1 to 100 steps");
        return steps.Select(step =>
        {
            if (step.Tool is "batch_execute" or "run_baked_tool" || !server.TryGetTool(step.Tool, out var tool))
                throw new ArgumentException("Nested, unknown or disabled workflow step");
            if (step.Args.ContainsKey("operation_id"))
                throw new ArgumentException("Set operation_id on the workflow only");
            McpServer.Validate(tool, step.Args);
            var risk = server.Service?.Authorize(tool, step.Args, preview) ?? (tool.ReadOnly ? Access.Read : Access.Write);
            return new Planned(step.Tool, risk, step.Args);
        }).ToList();
    }

    public async Task<Dictionary<string, object?>> RunAsync(McpServer server, string name, JsonObject? paramValues,
        bool preview = false, int start = 1)
    {
        var def = Get(name);
        var values = paramValues ?? new JsonObject();

        if (def.SchemaVersion != 1 || def.Product != null && def.Product != server.Service?.Product)
            throw new ArgumentException("Workflow version or product mismatch");
        if (def.Parameters.Any(k => values[k] == null) || values.Any(kv => !def.Parameters.Contains(kv.Key)))
            throw new ArgumentException("Supply exactly the declared parameters");
        var steps = def.Steps.Select(step => new BakedStep { Tool = step.Tool,
            Args = (JsonObject)Interpolate(step.Args, values)!, ContinueOnError = step.ContinueOnError }).ToList();
        var plan = Plan(server, steps, preview);
        if (start < 1 || start > plan.Count || plan.Take(start - 1).Any(s => s.risk > Access.Read ||
            s.tool is "connect" or "disconnect" or "switch_target" or "snapshot_model_state" or "report_task_result"))
            throw new ArgumentException("Resume may only skip read steps");
        if (preview) return new() { ["plan"] = plan, ["start_step"] = start, ["product"] = def.Product };
        var stepResults = new List<Dictionary<string, object?>>();
        int succeeded = 0;

        for (int i = start - 1; i < steps.Count; i++)
        {
            var step = steps[i];
            var resolvedArgs = step.Args;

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
                    ["error"] = McpServer.SafeMessage(ex)
                });
                if (!step.ContinueOnError || plan[i].risk > Access.Read)
                    break;
            }
        }

        return new Dictionary<string, object?>
        {
            ["ok"] = succeeded == steps.Count - start + 1,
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
                    : throw new ArgumentException("Missing workflow parameter");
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
