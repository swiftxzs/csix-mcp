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
    private readonly Dictionary<string, string> _completedOperations = new(StringComparer.Ordinal);
    private readonly Queue<string> _operationOrder = new();
    private readonly object _opLock = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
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
            msg = JsonNode.Parse(line);
        }
        catch (Exception ex)
        {
            return BuildErrorJson(null, -32700, $"Parse error: {ex.Message}");
        }

        if (msg is not JsonObject req)
            return null;

        var id = req["id"]?.DeepClone();
        var method = req["method"]?.GetValue<string>();
        var @params = req["params"] as JsonObject ?? new JsonObject();

        if (id is null)
            return null;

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

            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = JsonSerializer.SerializeToNode(result, JsonOpts)
            };
            return response.ToJsonString(JsonOpts);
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
        var opId = args["operation_id"]?.GetValue<string>();
        if (!tool.ReadOnly && !string.IsNullOrWhiteSpace(opId))
        {
            lock (_opLock)
            {
                if (_completedOperations.TryGetValue(opId, out var prevJson))
                {
                    var dupText = JsonSerializer.Serialize(new
                    {
                        duplicate_operation = true,
                        operation_id = opId,
                        note = "Operation already executed; returning cached outcome without re-running mutation.",
                        previous_result = JsonNode.Parse(prevJson)
                    }, PrettyJsonOpts);
                    return new { content = new[] { new { type = "text", text = dupText } }, isError = false };
                }
            }
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        _toast?.NotifyStart(toolName);
        try
        {
            var callTask = tool.Handler(args);
            object? result;
            if (_options.ToolTimeoutSeconds > 0)
            {
                using var cts = new CancellationTokenSource();
                var delay = Task.Delay(TimeSpan.FromSeconds(_options.ToolTimeoutSeconds), cts.Token);
                var winner = await Task.WhenAny(callTask, delay);
                if (winner != callTask)
                    throw new CsiError($"Tool '{toolName}' timed out after {_options.ToolTimeoutSeconds}s.", CsiErrorCode.OPERATION_TIMEOUT);
                cts.Cancel();
                result = await callTask;
            }
            else
            {
                result = await callTask;
            }

            sw.Stop();
            _toast?.NotifyComplete(toolName, ok: true, sw.ElapsedMilliseconds);
            var text = JsonSerializer.Serialize(result, PrettyJsonOpts);

            if (!tool.ReadOnly && !string.IsNullOrWhiteSpace(opId))
            {
                lock (_opLock)
                {
                    _completedOperations[opId] = text;
                    _operationOrder.Enqueue(opId);
                    while (_operationOrder.Count > 500)
                        _completedOperations.Remove(_operationOrder.Dequeue());
                }
            }

            if (_options.MaxResponseChars > 0 && text.Length > _options.MaxResponseChars)
            {
                var spillDir = Path.Combine(Path.GetTempPath(), "csibridge-mcp", "spill");
                Directory.CreateDirectory(spillDir);
                var spillPath = Path.Combine(spillDir, $"{toolName}_{DateTime.Now:yyyyMMdd_HHmmss}.json");
                await File.WriteAllTextAsync(spillPath, text, new UTF8Encoding(false));
                var preview = text[..Math.Min(4000, text.Length)];
                text = JsonSerializer.Serialize(new
                {
                    truncated = true,
                    total_chars = text.Length,
                    budget_chars = _options.MaxResponseChars,
                    full_output_path = spillPath,
                    preview
                }, PrettyJsonOpts);
            }

            return new
            {
                content = new[] { new { type = "text", text } },
                isError = false
            };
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
            return new
            {
                content = new[] { new { type = "text", text = errPayload } },
                isError = true
            };
        }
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
