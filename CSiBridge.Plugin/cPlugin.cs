using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Csix.Transport;
#if SAP2000
using SAP2000v1;
namespace SAP2000.Plugin;
#elif ETABS
using ETABSv1;
namespace ETABS.Plugin;
#else
using CSiBridge1;
namespace CSiBridge.Plugin;
#endif

internal static class HostProduct
{
    // Each host uses its product-specific API contract, even if multiple apps are open.
    internal static readonly string Name = typeof(cSapModel).Namespace! switch
    {
        "CSiBridge1" => "CSiBridge",
        "SAP2000v1" => "SAP2000",
        "ETABSv1" => "ETABS",
        _ => throw new NotSupportedException("Unknown CSI API namespace")
    };
    internal static readonly string Key = Name.ToLowerInvariant();
}

/// <summary>
/// CSI plugin entry point. Dispatches authenticated pipe calls on the application UI thread.
/// </summary>
public sealed class cPlugin : cPluginContract
{
    public int Info(ref string Text)
    {
        Text = $"{HostProduct.Name} MCP in-process host for csix (local named pipe)";
        return 0;
    }

    public void Main(ref cSapModel SapModel, ref cPluginCallback ISapPlugin)
    {
        var form = new PluginHostForm(SapModel, ISapPlugin);
        form.Show();
    }
}

internal sealed class PluginHostForm : Form
{
    private readonly cSapModel _sapModel;
    private readonly cPluginCallback _callback;
    private readonly string _pipeName;
    private readonly string _token;
    private readonly string _discoveryPath;
    private readonly CancellationTokenSource _cts = new();
    private readonly ListBox _logList;
    private int _callCount;

    public PluginHostForm(cSapModel sapModel, cPluginCallback callback)
    {
        _sapModel = sapModel;
        _callback = callback;

        int pid = Process.GetCurrentProcess().Id;
        _pipeName = PluginEndpoint.PipeName(HostProduct.Key, pid);
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

        var instancesDir = PluginEndpoint.DirectoryFor(HostProduct.Key);
        Directory.CreateDirectory(instancesDir);
        _discoveryPath = Path.Combine(instancesDir, PluginEndpoint.FileName(HostProduct.Key, pid));

        Text = $"{HostProduct.Name} MCP Host (PID {pid})";
        Width = 520;
        Height = 320;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = false;

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 42,
            Padding = new Padding(8, 6, 8, 4),
            Text = $"Listening on \\\\.\\pipe\\{_pipeName} (token-authenticated, local only)\nClose this window to stop the in-process MCP host."
        };

        _logList = new ListBox
        {
            Dock = DockStyle.Fill,
            HorizontalScrollbar = true
        };

        Controls.Add(_logList);
        Controls.Add(header);

        // Ensure Invoke can marshal calls even when a client attaches immediately.
        _ = Handle;
        WriteDiscoveryFile(pid);
        Log($"Started in-process Named Pipe host on {_pipeName}");
        _ = Task.Run(() => ServePipeLoopAsync(_cts.Token));
    }

    private void WriteDiscoveryFile(int pid)
    {
        var payload = new
        {
            pid,
            product = HostProduct.Key,
            pipeName = _pipeName,
            token = _token,
            startedAtUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        File.WriteAllText(_discoveryPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void Log(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        if (InvokeRequired)
            BeginInvoke(() => AppendLog(line));
        else
            AppendLog(line);
    }

    private void AppendLog(string line)
    {
        if (IsDisposed) return;
        _logList.Items.Add(line);
        if (_logList.Items.Count > 250) _logList.Items.RemoveAt(0);
        _logList.TopIndex = _logList.Items.Count - 1;
    }

    private const int MaxRequestBytes = 2 * 1024 * 1024;

    private async Task ServePipeLoopAsync(CancellationToken ct)
    {
        var pipeSecurity = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                AccessControlType.Allow));
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 65536,
                    outBufferSize: 65536,
                    pipeSecurity);

                await server.WaitForConnectionAsync(ct);

                using var reader = new StreamReader(server, new UTF8Encoding(false), leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                // Keep persistent pipe connection alive across multiple requests
                while (!ct.IsCancellationRequested && server.IsConnected)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (Encoding.UTF8.GetByteCount(line) > MaxRequestBytes)
                    {
                        await writer.WriteLineAsync("""{"ok":false,"error":"Request exceeds 2 MB limit"}""");
                        continue;
                    }

                    var resp = HandleRequest(line);
                    await writer.WriteLineAsync(resp.ToJsonString());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Pipe error: {ex.Message}");
            }
        }
    }

    private JsonObject HandleRequest(string line)
    {
        try
        {
            var req = JsonNode.Parse(line) as JsonObject
                ?? throw new InvalidOperationException("Invalid JSON request");

            var tok = req["token"]?.GetValue<string>();
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(tok ?? ""),
                    Encoding.UTF8.GetBytes(_token)))
            {
                return new JsonObject { ["ok"] = false, ["error"] = "Unauthorized: invalid session token" };
            }

            var proto = req["protocolVersion"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(proto) && proto != "1.0")
                return new JsonObject { ["ok"] = false, ["error"] = $"Unsupported protocolVersion '{proto}'" };

            var path = req["path"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Missing API path");
            var args = req["args"];

            if (req["product"] is JsonNode product && product.GetValue<string>() != HostProduct.Key)
                throw new InvalidOperationException("Wrong CSI product");

            // Marshal directly onto the CSI UI thread.
            JsonObject result = (JsonObject)Invoke(() =>
                InProcessInvoker.Invoke(_sapModel, typeof(cSapModel), path, args));

            result["requestId"] = req["requestId"]?.DeepClone();
            result["product"] = HostProduct.Key;
            int count = Interlocked.Increment(ref _callCount);
            Log($"#{count} {path}");
            return result;
        }
        catch (Exception ex)
        {
            Log($"ERR: {ex.Message}");
            return new JsonObject { ["ok"] = false, ["error"] = ex.Message };
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts.Cancel();
        try { if (File.Exists(_discoveryPath)) File.Delete(_discoveryPath); } catch { }
        try { _callback.Finish(0); } catch { }
        base.OnFormClosed(e);
    }
}
