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
