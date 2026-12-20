using CSiBridge.Mcp;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using System.Text.RegularExpressions;

// Some hidden CSI sessions rewrite plugin discovery flags or discard their entries on exit.
// Only restore a known csix entry if the application is closed and all other entries are unchanged.
internal sealed class RegistrationGuard : IDisposable
{
    readonly string path;
    readonly ProductConfig app;
    readonly string? original;
    static readonly Regex Block = new("<PlugIn>.*?</PlugIn>", RegexOptions.Singleline);

    public RegistrationGuard(ProductConfig app)
    {
        this.app = app;
        int v = app.IsEtabs ? 22 : 27;
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Computers and Structures", $"{app.DisplayName} {v}", $"{app.DisplayName}v{v}.settings");
        if (File.Exists(path) && !Running()) original = Block.Match(File.ReadAllText(path)).Value;
    }

    bool Running()
    {
        var processes = Process.GetProcessesByName(app.ProcessName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    public void Dispose()
    {
        if (string.IsNullOrEmpty(original) || !File.Exists(path)) return;
        // ApplicationExit can return while the hidden host is still flushing settings.
        if (!SpinWait.SpinUntil(() => !Running(), TimeSpan.FromSeconds(15)))
        {
            Console.Error.WriteLine($"Skipped registration cleanup: {app.DisplayName} still running.");
            return;
        }
        var data = File.ReadAllBytes(path);
        var text = new UTF8Encoding(false, true).GetString(data);
        var block = Block.Match(text);
        if (!block.Success || original == block.Value || Block.Matches(text).Count != 1) return;
        static XElement[] Entries(string xml) => XElement.Parse(XElement.Parse(xml).Value.TrimStart('\uFEFF'))
            .Elements("string").Select(n => XElement.Parse(n.Value.TrimStart('\uFEFF'))).ToArray();
        bool Ours(XElement e) => e.Element("m_name")?.Value == app.DisplayName + ".Plugin";
        var before = Entries(original);
        var after = Entries(block.Value);
        if (before.Count(Ours) != 1 || after.Count(Ours) > 1 ||
            !before.Where(e => !Ours(e)).Select(e => e.ToString()).SequenceEqual(after.Where(e => !Ours(e)).Select(e => e.ToString()))) return;
        var previous = before.Single(Ours);
        if (after.SingleOrDefault(Ours) is XElement current)
        {
            if (current.Element("m_found")?.Value != "false" || previous.Element("m_found")?.Value != "true") return;
            current.SetElementValue("m_found", "true");
            if (!XNode.DeepEquals(previous, current)) return;
        }
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, text.Remove(block.Index, block.Length).Insert(block.Index, original), new UTF8Encoding(false));
            if (Running() || !File.ReadAllBytes(path).SequenceEqual(data)) throw new IOException("CSI settings changed during cleanup");
            File.Replace(tmp, path, null);
            Console.WriteLine("Restored prior csix registration after hidden test session.");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
