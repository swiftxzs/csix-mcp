namespace Csix.Transport;

// Linked into each plugin as source. No gateway DLL is needed inside CSI.
internal static class PluginEndpoint
{
    internal static string DirectoryFor(string key, string? root = null) =>
        Path.Combine(root ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            $"{key}-mcp-cs", "instances");

    internal static string FileName(string key, int pid) => $"{key}-{pid}.json";
    internal static string PipeName(string key, int pid) => $"{key}-mcp-{pid}";
}

// One frame per turn. Enforce the limit while reading, before allocating a JSON string.
internal sealed class PipeFrames(Stream stream)
{
    internal const int RequestLimit = 2 * 1024 * 1024;
    internal const int ResponseLimit = 64 * 1024 * 1024;
    private readonly byte[] buffer = new byte[16384];
    private int start, end;
    private static readonly System.Text.UTF8Encoding Utf8 = new(false, true);

    internal async Task<string?> ReadAsync(int limit, CancellationToken token)
    {
        using var data = new MemoryStream();
        while (true)
        {
            if (start == end)
            {
                start = 0;
                end = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (end == 0)
                {
                    if (data.Length == 0) return null;
                    throw new InvalidDataException("Incomplete pipe frame");
                }
            }
            int newline = Array.IndexOf(buffer, (byte)'\n', start, end - start);
            int count = (newline < 0 ? end : newline) - start;
            if (data.Length + count > limit) throw new InvalidDataException("Pipe frame too large");
            data.Write(buffer, start, count);
            start += count;
            if (newline < 0) continue;
            start++;
            return Utf8.GetString(data.GetBuffer(), 0, (int)data.Length).TrimEnd('\r');
        }
    }
}

internal sealed class PipeSession(string product, string token)
{
    private readonly object gate = new();
    private readonly HashSet<string> ids = new();
    private readonly Queue<string> recent = new();
    internal bool Accept(System.Text.Json.Nodes.JsonObject request)
    {
        var id = (string?)request["requestId"];
        if ((string?)request["product"] != product || (string?)request["protocolVersion"] != "1.0" ||
            (string?)request["op"] != "invoke" || id == null || !Guid.TryParseExact(id, "N", out _) ||
            !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes((string?)request["token"] ?? ""),
                System.Text.Encoding.UTF8.GetBytes(token))) return false;
        lock (gate)
        {
            if (!ids.Add(id)) return false;
            recent.Enqueue(id);
            if (recent.Count > 4096) ids.Remove(recent.Dequeue());
            return true;
        }
    }
}
