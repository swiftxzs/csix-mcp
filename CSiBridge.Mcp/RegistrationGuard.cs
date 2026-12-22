using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace CSiBridge.Mcp;

// Some hidden CSI sessions rewrite plugin discovery flags or discard their entries on exit.
// Only restore a known csix entry if the application is closed and all other entries are unchanged.
internal sealed class RegistrationGuard
{
    readonly string path;
    readonly ProductConfig app;
    readonly string original;
    readonly Func<bool> running;
    static readonly Regex Block = new("<PlugIn>.*?</PlugIn>", RegexOptions.Singleline);

    RegistrationGuard(ProductConfig app, string path, string original, Func<bool> running)
    {
        this.app = app;
        this.path = path;
        this.original = original;
        this.running = running;
    }

    static XElement[] Entries(string xml) => XElement.Parse(XElement.Parse(xml).Value.TrimStart('\uFEFF'))
        .Elements("string").Select(n => XElement.Parse(n.Value.TrimStart('\uFEFF'))).ToArray();

    internal static RegistrationGuard? Capture(ProductConfig app, string? settings = null, Func<bool>? isRunning = null)
    {
        try
        {
            int v = app.IsEtabs ? 22 : 27;
            var path = settings ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Computers and Structures", $"{app.DisplayName} {v}", $"{app.DisplayName}v{v}.settings");
            if (!File.Exists(path)) return null;
            var blocks = Block.Matches(File.ReadAllText(path));
            if (blocks.Count != 1) return null;
            var guard = new RegistrationGuard(app, path, blocks[0].Value, isRunning ?? (() => Running(app)));
            if (guard.running()) return null;
            var record = Entries(guard.original).SingleOrDefault(guard.Ours);
            var dll = record?.Element("m_Path")?.Value;
            // m_found is often false here because SAP2000 and ETABS clear it on a normal exit.
            if (!File.Exists(dll) ||
                !string.Equals(Path.GetFileName(dll),app.DisplayName + ".Plugin.dll",StringComparison.OrdinalIgnoreCase))
                return null;
            return guard;
        }
        catch (Exception) { return null; } // Never prevent startup for unavailable or ambiguous preferences.
    }

    bool Ours(XElement e) => e.Element("m_name")?.Value == app.DisplayName + ".Plugin";

    static bool Running(ProductConfig app)
    {
        var processes = Process.GetProcessesByName(app.ProcessName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    internal string Restore()
    {
        try { return RestoreCore(); }
        catch (Exception ex) { return "check configuration_doctor: " + ex.GetType().Name; }
    }

    string RestoreCore()
    {
        if (!File.Exists(path)) return "settings unavailable";
        var timer = Stopwatch.StartNew();
        while (running())
        {
            if (timer.Elapsed >= TimeSpan.FromSeconds(12)) return "skipped: application running";
            Thread.Sleep(150);
        }
        var data = File.ReadAllBytes(path);
        var text = new UTF8Encoding(false, true).GetString(data);
        var block = Block.Match(text);
        if (!block.Success || Block.Matches(text).Count != 1) return "skipped: settings layout changed";
        if (original == block.Value) return "unchanged";
        var before = Entries(original);
        var after = Entries(block.Value);
        if (before.Count(Ours) != 1 || after.Count(Ours) > 1 ||
            !before.Where(e => !Ours(e)).Select(e => e.ToString()).SequenceEqual(after.Where(e => !Ours(e)).Select(e => e.ToString()))) return "skipped: other plugin changes";
        var previous = before.Single(Ours);
        if (!File.Exists(previous.Element("m_Path")?.Value)) return "skipped: DLL missing";
        if (after.SingleOrDefault(Ours) is XElement current)
        {
            if (XNode.DeepEquals(previous, current)) return "unchanged";
            if (current.Element("m_found")?.Value != "false") return "skipped: other plugin changes";
            current.SetElementValue("m_found", "true");
            if (current.Element("m_Info") is { IsEmpty: true } info && previous.Element("m_Info") is { } saved)
                info.ReplaceWith(new XElement(saved));
            if (!XNode.DeepEquals(previous, current)) return "skipped: other plugin changes";
        }
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, text.Remove(block.Index, block.Length).Insert(block.Index, original), new UTF8Encoding(false));
            if (running() || !File.ReadAllBytes(path).SequenceEqual(data)) throw new IOException("CSI settings changed during cleanup");
            File.Replace(tmp, path, null);
            return "restored";
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
