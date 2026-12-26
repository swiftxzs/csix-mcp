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

public sealed record McpImageContent(string Base64Data, string MimeType = "image/png");

public sealed record McpRichResult(object? Data, IReadOnlyList<McpImageContent> Images);

public sealed class McpServerOptions
{
    public int MaxRisk { get; init; } = 5;
    public bool ReadOnlyMode { get; init; } = false;
    public HashSet<string>? EnabledToolsets { get; init; } = null; // null = all
    public HashSet<string>? AllowedToolNames { get; init; } = null; // optional profile allowlist
    public int MaxResponseChars { get; init; } = 120_000;
    public int ToolTimeoutSeconds { get; init; } = 300;
    public string? ProductDisplayName { get; init; } = null;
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
    internal Engineering? Service { get; set; }
    private int _active;
    private volatile string _state = "idle";
    internal string State => _state;
    private sealed record Outcome(string Tool, string Digest, string Text, bool Failed);
    private readonly Dictionary<string, Outcome> _completedOperations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);
    private readonly Queue<string> _operationOrder = new();
    private readonly object _opLock = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource> _activeRequests = new(StringComparer.Ordinal);
    private Func<string, Task>? _notificationSink;
    private static readonly AsyncLocal<Func<double, double?, string?, Task>?> CurrentProgress = new();

    private string ProductLabel => _options.ProductDisplayName ?? (_name.Contains("sap2000", StringComparison.OrdinalIgnoreCase)
        ? "SAP2000" : _name.Contains("etabs", StringComparison.OrdinalIgnoreCase) ? "ETABS" : "CSiBridge");

    internal static Task ReportProgressAsync(double progress, double? total = null, string? message = null)
    {
        var sink = CurrentProgress.Value;
        return sink is null ? Task.CompletedTask : sink(progress, total, message);
    }

    internal static void ReportProgress(double progress, double? total = null, string? message = null)
    {
        var sink = CurrentProgress.Value;
        if (sink is not null) _ = sink(progress, total, message);
    }

    internal void SetNotificationSink(Func<string, Task>? sink) => _notificationSink = sink;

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

        var props = tool.InputSchema["properties"]!.AsObject();
        if (!tool.ReadOnly || tool.Name is "connect" or "disconnect")
        {
            props["operation_id"] = SchemaBuilder.Str("Unique per mutation within this gateway session");
            if (tool.Name is "call_api" or "run_analysis" or "run_design" or "run_bridge_design_batches" or "start_bridge_design_job" or "resume_bridge_design_job" or "cancel_bridge_design_job")
                props["confirm_execution"] = SchemaBuilder.Bool("Confirm execution after review");
            if (tool.Name is "disconnect" or "manage_checkpoints" or "open_model" or "new_blank_model" or "new_bridge_model")
                props["confirm_model"] = SchemaBuilder.Str("Active full path or UNSAVED for an empty model");
            if (tool.Name is "disconnect" or "manage_checkpoints" or "open_model" or "new_blank_model" or "new_bridge_model" or "cleanup_bridge_design_job" or "delete_baked_tool" or "edit_table" or "set_model_locked" or "update_bridge_object")
                props["confirm_destructive"] = SchemaBuilder.Bool("Confirm destructive operation after review");
            if (!tool.ReadOnly && tool.Toolset == "core")
            {
                props["expected_units"] = SchemaBuilder.Str("Require these current units");
                props["expected_model"] = SchemaBuilder.Str("Require this current model path");
                props["expected_revision"] = SchemaBuilder.Int("Require this gateway revision");
                props["expect_after"] = SchemaBuilder.Object();
                props["checkpoint_before"] = SchemaBuilder.Bool("Save and checkpoint before changing the model");
            }
        }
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
        Validate(tool, args);
        return Service?.Execute(tool, args) ?? tool.Handler(args);
    }

    internal static void Validate(McpToolDef tool, JsonObject args)
    {
        if (args["max_rows"] is JsonValue limit && limit.TryGetValue<int>(out var size) && size is < 1 or > 10000 ||
            args["cursor"] is JsonValue cursor && cursor.TryGetValue<int>(out var offset) && (offset < 0 || args.ContainsKey("csv_path")))
            throw new ArgumentException("Use nonnegative cursor, no simultaneous CSV, and max_rows 1 to 10000");
        if (tool.InputSchema["required"] is JsonArray required)
            foreach (var key in required)
                if (args[(string)key!] is null) throw new ArgumentException($"Missing {key}");
        foreach (var (key, value) in args)
        {
            if (tool.InputSchema["properties"]?[key] is not JsonObject prop)
                throw new ArgumentException($"Unknown argument {key} for {tool.Name}");
            Check(value, prop, key);
        }
        static void Check(JsonNode? value, JsonObject prop, string key)
        {
            bool valid = (string?)prop["type"] switch
            {
                "boolean" => value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
                "number" => value?.GetValueKind() == JsonValueKind.Number && double.IsFinite((double)value),
                "integer" => value is JsonValue v && v.TryGetValue<int>(out _),
                "array" => value is JsonArray,
                "object" => value is JsonObject,
                "string" => value?.GetValueKind() == JsonValueKind.String,
                _ => true
            };
            if (!valid || prop["enum"] is JsonArray allowed && !allowed.Any(x => JsonNode.DeepEquals(x, value)))
                throw new ArgumentException($"Invalid {key}");
            if (value is JsonArray array && prop["items"] is JsonObject item)
                foreach (var element in array) Check(element, item, key);
        }
    }

    public async Task RunStdioAsync(Stream? inputStream = null, Stream? outputStream = null)
    {
        using var reader = new StreamReader(inputStream ?? Console.OpenStandardInput(), new UTF8Encoding(false), leaveOpen: inputStream is not null);
        using var writer = new StreamWriter(outputStream ?? Console.OpenStandardOutput(), new UTF8Encoding(false), leaveOpen: outputStream is not null) { AutoFlush = true };
        using var writeLock = new SemaphoreSlim(1, 1);

        async Task WriteLineSafeAsync(string text)
        {
            await writeLock.WaitAsync();
            try { await writer.WriteLineAsync(text); }
            finally { writeLock.Release(); }
        }

        _notificationSink = WriteLineSafeAsync;
        var pending = new List<Task>();
        try
        {
            while (true)
            {
                var line = await reader.ReadLineAsync();
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Keep notifications/cancelled and lightweight calls responsive while a long tool runs.
                var task = Task.Run(async () =>
                {
                    var responseLine = await HandleLineAsync(line);
                    if (responseLine is not null)
                        await WriteLineSafeAsync(responseLine);
                });
                pending.Add(task);
                pending.RemoveAll(t => t.IsCompleted);
            }
            if (pending.Count > 0)
                await Task.WhenAll(pending);
        }
        finally
        {
            _notificationSink = null;
        }
    }

    private static string RequestKey(JsonNode id) => id.ToJsonString();

    private void CancelRequest(JsonObject @params)
    {
        if (@params["requestId"] is JsonNode rid && _activeRequests.TryGetValue(RequestKey(rid), out var cts))
        {
            try { cts.Cancel(); } catch { }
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
        {
            if (method == "notifications/cancelled" && req["params"] is JsonObject cancelParams)
                CancelRequest(cancelParams);
            return null;
        }

        var id = req["id"]?.DeepClone();
        if (req.ContainsKey("params") && req["params"] is not JsonObject)
            return BuildErrorJson(id, -32602, "Expected an object for params");

        var @params = req["params"] as JsonObject ?? new JsonObject();
        if (method is "tools/call" or "prompts/get" &&
            (@params["name"]?.GetValueKind() != JsonValueKind.String ||
             (@params.ContainsKey("arguments") && @params["arguments"] is not JsonObject)))
            return BuildErrorJson(id, -32602, "Expected a string name and optional arguments object");

        CancellationTokenSource? reqCts = null;
        string? reqKey = null;
        if (method == "tools/call" && id is not null)
        {
            reqCts = new CancellationTokenSource();
            reqKey = RequestKey(id);
            _activeRequests[reqKey] = reqCts;
        }

        try
        {
            object? result = method switch
            {
                "initialize" => HandleInitialize(@params),
                "ping" => new JsonObject(),
                "tools/list" => HandleToolsList(),
                "tools/call" => await HandleToolsCallAsync(@params, externalToken: reqCts?.Token ?? default),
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
            return BuildErrorJson(id, -32603, SafeMessage(ex));
        }
        finally
        {
            if (reqKey is not null) _activeRequests.TryRemove(reqKey, out _);
            reqCts?.Dispose();
        }
    }

    private object HandleInitialize(JsonObject @params)
    {
        var protocolVersion = @params["protocolVersion"]?.GetValue<string>() ?? "2024-11-05";
        var modeNote = _options.ReadOnlyMode
            ? "This server is running in --read-only mode; mutations are disabled."
            : "Always inspect the active model path and units first (connect -> get_model_profile or status), prefer read-only audit/review tools before editing, and obtain explicit confirmation for execution/destructive actions (confirm_execution / confirm_destructive).";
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
            },
            instructions = $"csix {_version} ({ProductLabel}) local CSI OAPI gateway. {modeNote} Report exact units, load cases/combinations, and CSI provenance; do not infer code compliance without explicit engineering checks."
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

    internal async Task<object> HandleToolsCallAsync(JsonObject @params, Func<Task>? before = null, CancellationToken externalToken = default)
    {
        var toolName = @params["name"]?.GetValue<string>()
            ?? throw new ArgumentException("Missing tool name");

        if (!_tools.TryGetValue(toolName, out var tool))
            throw new McpMethodNotFoundException($"Unknown tool: {toolName}");

        var args = @params["arguments"] as JsonObject ?? new JsonObject();
        var progressToken = (@params["_meta"] as JsonObject)?["progressToken"]?.DeepClone();

        bool mutation = !tool.ReadOnly || toolName is "connect" or "disconnect" or "switch_target";
        var opId = mutation && args["operation_id"]?.GetValueKind() == JsonValueKind.String ? (string?)args["operation_id"] : null;
        var digest = opId == null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(args)));
        bool acquired = false;
        bool reserved = false;
        Task? timedOutWorker = null;
        var tracking = toolName == "run_bridge_design_batches" ? new BridgeJob.Tracking() : null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (opId != null && (string.IsNullOrWhiteSpace(opId) || opId.Length > 128))
                throw new ArgumentException("Use a nonblank operation_id up to 128 characters");
            if (opId != null)
            {
                Outcome? previous;
                lock (_opLock)
                {
                    if (!_completedOperations.TryGetValue(opId, out previous))
                        reserved = _inFlight.Add(opId);
                }
                if (previous != null && previous.Tool == toolName && previous.Digest == digest)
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
                    throw new CsiError("Operation ID is in progress or belongs to a different request.",
                        CsiErrorCode.DUPLICATE_OPERATION, "Wait for the original call and inspect its outcome.");
            }

            if (mutation)
            {
                acquired = Interlocked.CompareExchange(ref _active, 1, 0) == 0;
                if (!acquired) throw new CsiError("Previous operation still running", CsiErrorCode.OPERATION_TIMEOUT);
                _state = "running";
            }
            _toast?.NotifyStart(toolName);
            var result = await StaExecutor.WithDeadlineAsync(async () =>
            {
                if (tracking != null) BridgeJob.Current.Value = tracking;
                if ((progressToken is not null && _notificationSink is not null) || _toast is not null)
                {
                    var sink = _notificationSink;
                    var toast = _toast;
                    var activeTool = toolName;
                    CurrentProgress.Value = (progress, total, message) =>
                    {
                        if (!string.IsNullOrEmpty(message))
                            toast?.NotifyProgress(activeTool, total is > 0 ? $"[{progress:G4}/{total.Value:G4}] {message}" : message);
                        if (progressToken is null || sink is null) return Task.CompletedTask;
                        var p = new JsonObject { ["progressToken"] = progressToken.DeepClone(), ["progress"] = progress };
                        if (total.HasValue) p["total"] = total.Value;
                        if (!string.IsNullOrEmpty(message)) p["message"] = message;
                        var note = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/progress", ["params"] = p };
                        return sink(note.ToJsonString(JsonOpts));
                    };
                }
                if (before != null)
                {
                    Validate(tool, args);
                    Service?.Authorize(tool, args);
                    await before();
                }
                return await InvokeToolInternalAsync(toolName, args);
            },
                TimeSpan.FromSeconds(_options.ToolTimeoutSeconds), worker =>
                {
                    timedOutWorker = worker;
                    tracking?.Job?.GatewayExpired();
                }, external: externalToken);
            object? payloadData = result is McpRichResult rich ? rich.Data : result;
            bool failed = payloadData is Dictionary<string, object?> map && map.GetValueOrDefault("ok") is false;
            var text = await SpillIfNeededAsync(toolName, JsonSerializer.Serialize(payloadData, PrettyJsonOpts));
            if (acquired) _state = failed ? "failed" : "completed";
            _toast?.NotifyComplete(toolName, ok: !failed, sw.ElapsedMilliseconds);
            if (reserved) CompleteOperation(opId!, new(toolName, digest, text, failed));
            if (result is McpRichResult richResult && richResult.Images.Count > 0)
            {
                var content = new List<object>(1 + richResult.Images.Count) { new { type = "text", text } };
                foreach (var img in richResult.Images)
                    content.Add(new { type = "image", data = img.Base64Data, mimeType = img.MimeType });
                return new { content, isError = failed };
            }
            return new { content = new[] { new { type = "text", text } }, isError = failed };
        }
        catch (Exception ex)
        {
            if (acquired) _state = ex is TimeoutException or OperationCanceledException ? "timeout_unknown" : "failed";
            sw.Stop();
            var (code, hint) = ex switch
            {
                CsiError ce => (ce.Code.ToString(), ce.RecoveryHint),
                OperationCanceledException => ("CANCELLED", $"Operation was cancelled. Inspect {ProductLabel} model state before retrying."),
                TimeoutException => (CsiErrorCode.OPERATION_TIMEOUT.ToString(), $"Inspect {ProductLabel} for modal dialogs or long-running analysis before retrying."),
                ArgumentException or FormatException or OverflowException => (CsiErrorCode.INVALID_ARGUMENT.ToString(), "Check required parameters and types in tools/list or api_doc."),
                IOException or System.Runtime.InteropServices.COMException => (CsiErrorCode.CONNECTION_LOST.ToString(), "Reconnect and verify model state."),
                _ => (CsiErrorCode.INTERNAL_ERROR.ToString(), $"Inspect health() and {ProductLabel} connection state.")
            };
            _toast?.NotifyComplete(toolName, ok: false, sw.ElapsedMilliseconds, $"{code}: {ex.Message}");
            var errPayload = JsonSerializer.Serialize(new
            {
                error_code = code,
                tool = toolName,
                message = SafeMessage(ex),
                recovery_hint = tracking?.Job?.Hint ?? hint
            }, PrettyJsonOpts);
            // An exception may follow a partial write. Never silently retry that mutation.
            if (reserved)
            {
                var outcome = new Outcome(toolName, digest, errPayload, true);
                if (timedOutWorker is { IsCompleted: false })
                    _ = timedOutWorker.ContinueWith(_ => CompleteOperation(opId!, outcome), TaskScheduler.Default);
                else
                    CompleteOperation(opId!, outcome);
            }
            return new { content = new[] { new { type = "text", text = errPayload } }, isError = true };
        }
        finally
        {
            if (acquired)
            {
                if (timedOutWorker is { IsCompleted: false })
                    _ = timedOutWorker.ContinueWith(_ => Interlocked.Exchange(ref _active, 0), TaskScheduler.Default);
                else Interlocked.Exchange(ref _active, 0);
            }
        }
    }

    internal static string SafeMessage(Exception ex) => ex is ArgumentException or CsiError or TimeoutException or OperationCanceledException
        ? System.Text.RegularExpressions.Regex.Replace(ex.Message, @"(?:[A-Za-z]:\\|\\\\)[^'""\r\n]*", "[local path]")
        : "Operation failed. Inspect local diagnostics and verify state before retrying.";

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
