using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CSiBridge.Mcp;

public sealed class McpToolDef
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required JsonObject InputSchema { get; init; }
    public required Func<JsonObject, Task<object?>> Handler { get; init; }
    public string Toolset { get; init; } = "core";
    public bool ReadOnly { get; init; } = false;
    public bool Destructive { get; init; } = false;
    public bool Idempotent { get; init; } = false;
}

public sealed class McpPromptArg
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool Required { get; init; } = false;
}

public sealed class McpPromptDef
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public List<McpPromptArg> Arguments { get; init; } = [];
    public required Func<JsonObject, string> Render { get; init; }
}

public sealed class McpServerOptions
{
    public bool ReadOnlyMode { get; init; } = false;
    public HashSet<string>? EnabledToolsets { get; init; } = null; // null = all
    public HashSet<string>? AllowedToolNames { get; init; } = null; // optional profile allowlist
    public int MaxResponseChars { get; init; } = 120_000;
    public int ToolTimeoutSeconds { get; init; } = 300;
}

/// <summary>
/// Spec-compliant MCP stdio JSON-RPC 2.0 server with toolsets, --read-only enforcement,
/// MCP tool annotations, built-in prompts, and response size budgets.
/// </summary>
public sealed class McpServer
{
    private readonly string _name;
    private readonly string _version;
    private readonly McpServerOptions _options;
    private readonly ActivityToast? _toast;
    private readonly Dictionary<string, McpToolDef> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpPromptDef> _prompts = new(StringComparer.Ordinal);
    private sealed record Outcome(string Tool, string Text, bool Failed);
    private readonly Dictionary<string, Outcome> _completedOperations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Queue<string> _operationOrder = new();
    private readonly object _opLock = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNamingPolicy = null
    };

    private static readonly JsonSerializerOptions PrettyJsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = null
    };

    public McpServer(string name, string version, McpServerOptions? options = null, ActivityToast? toast = null)
    {
        _name = name;
        _version = version;
        _options = options ?? new McpServerOptions();
        _toast = toast;
    }

    public McpServerOptions Options => _options;

    public void AddTool(McpToolDef tool)
    {
        if (_options.ReadOnlyMode && !tool.ReadOnly)
            return;

        if (_options.AllowedToolNames is not null && !_options.AllowedToolNames.Contains(tool.Name))
            return;

        if (_options.EnabledToolsets is not null &&
            !_options.EnabledToolsets.Contains("all") &&
            !_options.EnabledToolsets.Contains(tool.Toolset))
            return;

        _tools[tool.Name] = tool;
    }

    public void AddPrompt(McpPromptDef prompt) => _prompts[prompt.Name] = prompt;

    public IReadOnlyCollection<McpToolDef> Tools => _tools.Values;
    public IReadOnlyCollection<McpPromptDef> Prompts => _prompts.Values;

    public bool TryGetTool(string name, out McpToolDef tool) => _tools.TryGetValue(name, out tool!);

    public Task<object?> InvokeToolInternalAsync(string name, JsonObject args)
    {
        StaExecutor.Token.ThrowIfCancellationRequested();
        if (!_tools.TryGetValue(name, out var tool))
            throw new CsiError($"Tool '{name}' is not available (unknown or disabled by --read-only / --toolsets)");
        return tool.Handler(args);
    }

    public async Task RunStdioAsync(Stream? inputStream = null, Stream? outputStream = null)
    {
        using var reader = new StreamReader(inputStream ?? Console.OpenStandardInput(), new UTF8Encoding(false), leaveOpen: inputStream is not null);
        using var writer = new StreamWriter(outputStream ?? Console.OpenStandardOutput(), new UTF8Encoding(false), leaveOpen: outputStream is not null) { AutoFlush = true };

        while (true)
        {
            var line = await reader.ReadLineAsync();
            if (line is null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            var responseLine = await HandleLineAsync(line);
            if (responseLine is not null)
                await writer.WriteLineAsync(responseLine);
        }
    }

    /// <summary>
    /// Processes a single JSON-RPC line (used by both stdio loop and headless --selftest handshake).
    /// Returns null for notifications.
    /// </summary>
    public async Task<string?> HandleLineAsync(string line)
    {
        JsonNode? msg;
        try
        {
            msg = JsonNode.Parse(line, documentOptions: new() { AllowDuplicateProperties = false });
        }
        catch (Exception ex)
        {
            return BuildErrorJson(null, -32700, $"Parse error: {ex.Message}");
        }

        if (msg is not JsonObject req ||
            req["jsonrpc"] is not JsonValue version || !version.TryGetValue<string>(out var rpc) || rpc != "2.0" ||
            req["method"] is not JsonValue methodNode || !methodNode.TryGetValue<string>(out var method) ||
            req["id"]?.GetValueKind() is not (null or JsonValueKind.String or JsonValueKind.Number))
            return BuildErrorJson(null, -32600, "Invalid JSON-RPC request");

        if (!req.ContainsKey("id"))
            return null;

        var id = req["id"]?.DeepClone();
        if (req.ContainsKey("params") && req["params"] is not JsonObject)
            return BuildErrorJson(id, -32602, "Expected an object for params");

        var @params = req["params"] as JsonObject ?? new JsonObject();
        if (method is "tools/call" or "prompts/get" &&
            (@params["name"]?.GetValueKind() != JsonValueKind.String ||
             (@params.ContainsKey("arguments") && @params["arguments"] is not JsonObject)))
            return BuildErrorJson(id, -32602, "Expected a string name and optional arguments object");

        try
        {
            object? result = method switch
            {
                "initialize" => HandleInitialize(@params),
                "ping" => new JsonObject(),
                "tools/list" => HandleToolsList(),
                "tools/call" => await HandleToolsCallAsync(@params),
                "prompts/list" => HandlePromptsList(),
                "prompts/get" => HandlePromptsGet(@params),
                "resources/list" => new { resources = Array.Empty<object>() },
                _ => throw new McpMethodNotFoundException($"Unknown method: {method}")
            };

            // Serialize directly, avoiding an intermediate DOM for large tool results.
            return JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }, JsonOpts);
        }
        catch (McpMethodNotFoundException ex)
        {
            return BuildErrorJson(id, -32601, ex.Message);
        }
        catch (Exception ex)
        {
            return BuildErrorJson(id, -32603, ex.Message);
        }
    }

    private object HandleInitialize(JsonObject @params)
    {
        var protocolVersion = @params["protocolVersion"]?.GetValue<string>() ?? "2024-11-05";
        return new
        {
            protocolVersion,
            capabilities = new
            {
                tools = new { listChanged = false },
                prompts = new { listChanged = false }
            },
            serverInfo = new
            {
                name = _name,
                version = _version
            }
        };
    }

    private object HandleToolsList()
    {
        var list = _tools.Values.Select(t => new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["inputSchema"] = t.InputSchema.DeepClone(),
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = t.ReadOnly,
                ["destructiveHint"] = t.Destructive,
                ["idempotentHint"] = t.Idempotent,
                ["openWorldHint"] = false
            }
        }).ToList();

        return new JsonObject { ["tools"] = new JsonArray(list.ToArray<JsonNode?>()) };
    }

    private object HandlePromptsList()
    {
        var list = _prompts.Values.Select(p =>
        {
            var argsArr = new JsonArray();
            foreach (var a in p.Arguments)
            {
                argsArr.Add(new JsonObject
                {
                    ["name"] = a.Name,
                    ["description"] = a.Description,
                    ["required"] = a.Required
                });
            }
            return (JsonNode)new JsonObject
            {
                ["name"] = p.Name,
                ["description"] = p.Description,
                ["arguments"] = argsArr
            };
        }).ToArray();

        return new JsonObject { ["prompts"] = new JsonArray(list) };
    }

    private object HandlePromptsGet(JsonObject @params)
    {
        var name = @params["name"]?.GetValue<string>()
            ?? throw new ArgumentException("Missing prompt name");
        if (!_prompts.TryGetValue(name, out var prompt))
            throw new McpMethodNotFoundException($"Unknown prompt: {name}");

        var args = @params["arguments"] as JsonObject ?? new JsonObject();
        var text = prompt.Render(args);
        return new
        {
            description = prompt.Description,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new { type = "text", text }
                }
            }
        };
    }

    private async Task<object> HandleToolsCallAsync(JsonObject @params)
    {
        var toolName = @params["name"]?.GetValue<string>()
            ?? throw new ArgumentException("Missing tool name");

        if (!_tools.TryGetValue(toolName, out var tool))
            throw new McpMethodNotFoundException($"Unknown tool: {toolName}");

        var args = @params["arguments"] as JsonObject ?? new JsonObject();
        if (args["operation_id"] is JsonNode key && key.GetValueKind() != JsonValueKind.String)
            throw new ArgumentException("operation_id must be a string");
        var opId = tool.ReadOnly ? null : args["operation_id"]?.GetValue<string>();
        bool reserved = false;
        Task? timedOutWorker = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!string.IsNullOrWhiteSpace(opId))
            {
                Outcome? previous;
                lock (_opLock)
                {
                    if (!_completedOperations.TryGetValue(opId, out previous))
                        reserved = _inFlight.Add(opId);
                }
                if (previous != null && previous.Tool == toolName)
                {
                    var replay = JsonSerializer.Serialize(new
                    {
                        duplicate_operation = true,
                        operation_id = opId,
                        note = "Cached outcome; mutation was not repeated.",
                        previous_result = JsonNode.Parse(previous.Text)
                    }, PrettyJsonOpts);
                    return new { content = new[] { new { type = "text", text = replay } }, isError = previous.Failed };
                }
                if (!reserved)
                    throw new CsiError("Operation ID is in progress or belongs to a different tool.",
                        CsiErrorCode.DUPLICATE_OPERATION, "Wait for the original call and inspect its outcome.");
            }

            _toast?.NotifyStart(toolName);
            var result = await StaExecutor.WithDeadlineAsync(() => tool.Handler(args),
                TimeSpan.FromSeconds(_options.ToolTimeoutSeconds), worker => timedOutWorker = worker);
            var text = await SpillIfNeededAsync(toolName, JsonSerializer.Serialize(result, PrettyJsonOpts));
            _toast?.NotifyComplete(toolName, ok: true, sw.ElapsedMilliseconds);
            if (reserved) CompleteOperation(opId!, new(toolName, text, false));
            return new { content = new[] { new { type = "text", text } }, isError = false };
        }
        catch (Exception ex)
        {
            sw.Stop();
            var (code, hint) = ex switch
            {
                CsiError ce => (ce.Code.ToString(), ce.RecoveryHint),
                TimeoutException => (CsiErrorCode.OPERATION_TIMEOUT.ToString(), "Inspect CSiBridge for modal dialogs or long-running analysis before retrying."),
                ArgumentException => (CsiErrorCode.INVALID_ARGUMENT.ToString(), "Check required parameters and types in tools/list or api_doc."),
                _ => (CsiErrorCode.INTERNAL_ERROR.ToString(), "Inspect health() and CSiBridge connection state.")
            };
            _toast?.NotifyComplete(toolName, ok: false, sw.ElapsedMilliseconds, $"{code}: {ex.Message}");
            var errPayload = JsonSerializer.Serialize(new
            {
                error_code = code,
                tool = toolName,
                message = ex.Message,
                recovery_hint = hint
            }, PrettyJsonOpts);
            // An exception may follow a partial write. Never silently retry that mutation.
            if (reserved)
            {
                var outcome = new Outcome(toolName, errPayload, true);
                if (timedOutWorker is { IsCompleted: false })
                    _ = timedOutWorker.ContinueWith(_ => CompleteOperation(opId!, outcome), TaskScheduler.Default);
                else
                    CompleteOperation(opId!, outcome);
            }
            return new { content = new[] { new { type = "text", text = errPayload } }, isError = true };
        }
    }

    private void CompleteOperation(string id, Outcome outcome)
    {
        lock (_opLock)
        {
            _inFlight.Remove(id);
            _completedOperations[id] = outcome;
            _operationOrder.Enqueue(id);
            while (_operationOrder.Count > 500)
                _completedOperations.Remove(_operationOrder.Dequeue());
        }
    }

    private async Task<string> SpillIfNeededAsync(string toolName, string text)
    {
        int budget = _options.MaxResponseChars;
        if (budget <= 0 || text.Length <= budget) return text;

        var spillDir = Path.Combine(Path.GetTempPath(), "csibridge-mcp", "spill");
        Directory.CreateDirectory(spillDir);
        var spillPath = Path.Combine(spillDir, $"{toolName}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(spillPath, text, new UTF8Encoding(false));
        return JsonSerializer.Serialize(new
        {
            truncated = true,
            total_chars = text.Length,
            budget_chars = budget,
            full_output_path = spillPath,
            preview = text[..Math.Min(4000, budget / 2)]
        }, PrettyJsonOpts);
    }

    private static string BuildErrorJson(JsonNode? id, int code, string message)
    {
        var response = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        return response.ToJsonString(JsonOpts);
    }

    private sealed class McpMethodNotFoundException(string message) : Exception(message);
}

public static class SchemaBuilder
{
    public static JsonObject Object(
        Dictionary<string, JsonObject>? properties = null,
        string[]? required = null)
    {
        var obj = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject()
        };

        if (properties is not null)
        {
            var props = (JsonObject)obj["properties"]!;
            foreach (var (k, v) in properties)
                props[k] = v;
        }

        if (required is { Length: > 0 })
        {
            var reqArr = new JsonArray();
            foreach (var r in required)
                reqArr.Add(r);
            obj["required"] = reqArr;
        }

        return obj;
    }

    public static JsonObject Str(string desc, string[]? enumValues = null, string? defaultVal = null)
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = desc };
        if (enumValues is { Length: > 0 })
        {
            var arr = new JsonArray();
            foreach (var e in enumValues) arr.Add(e);
            o["enum"] = arr;
        }
        if (defaultVal is not null) o["default"] = defaultVal;
        return o;
    }

    public static JsonObject Int(string desc, int? defaultVal = null)
    {
        var o = new JsonObject { ["type"] = "integer", ["description"] = desc };
        if (defaultVal.HasValue) o["default"] = defaultVal.Value;
        return o;
    }

    public static JsonObject Num(string desc, double? defaultVal = null)
    {
        var o = new JsonObject { ["type"] = "number", ["description"] = desc };
        if (defaultVal.HasValue) o["default"] = defaultVal.Value;
        return o;
    }

    public static JsonObject Bool(string desc, bool? defaultVal = null)
    {
        var o = new JsonObject { ["type"] = "boolean", ["description"] = desc };
        if (defaultVal.HasValue) o["default"] = defaultVal.Value;
        return o;
    }

    public static JsonObject ArrayOf(string itemType, string desc) => new()
    {
        ["type"] = "array",
        ["description"] = desc,
        ["items"] = new JsonObject { ["type"] = itemType }
    };

    public static JsonObject Any(string desc) => new()
    {
        ["description"] = desc
    };
}
