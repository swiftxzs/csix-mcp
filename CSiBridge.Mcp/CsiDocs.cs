using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CSiBridge.Mcp;

public sealed class DocEntry
{
    public string Key { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Class { get; set; }
    public string? Method { get; set; }
    public string Topic { get; set; } = "";
    public string Signature { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new();
    public string Returns { get; set; } = "";
    public string Remarks { get; set; } = "";
    public string Example { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
}

/// <summary>
/// Dual-CHM API documentation indexer (classic OAPI + Sandcastle Bridge Modeler)
/// plus local CSiBridge PDF manual catalog reader (Manuals\BridgeDocs.xml).
/// </summary>
public sealed class CsiDocs
{
    private readonly string _installDir;
    private readonly ProductConfig _product;
    private readonly string _cacheRoot;
    private readonly string _cacheDir;
    private readonly string _docsDir;
    private readonly string _indexPath;
    private Dictionary<string, DocEntry>? _index;
    private readonly object _lock = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CsiDocs> _siblings = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public CsiDocs(string installDir, ProductConfig? product = null)
        : this(installDir, product ?? ProductConfig.CSiBridge,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    internal CsiDocs(string installDir, ProductConfig product, string cacheRoot)
    {
        _installDir = installDir;
        _product = product;
        _cacheRoot = cacheRoot;
        _cacheDir = System.IO.Path.Combine(cacheRoot, $"{_product.Key}-mcp-cs");
        _docsDir = System.IO.Path.Combine(_cacheDir, "docs");
        _indexPath = System.IO.Path.Combine(_cacheDir, "index.json");
    }

    internal CsiDocs ForProduct(string installDir, ProductConfig product)
    {
        if (product.Key == _product.Key && string.Equals(installDir, _installDir, StringComparison.OrdinalIgnoreCase))
            return this;
        return _siblings.GetOrAdd($"{product.Key}|{installDir}", _ => new CsiDocs(installDir, product, _cacheRoot));
    }

    private sealed class ChmMeta
    {
        public string Path { get; set; } = "";
        public long MtimeTicks { get; set; }
    }

    private sealed class IndexFile
    {
        public List<ChmMeta> Chms { get; set; } = [];
        public Dictionary<string, DocEntry> Entries { get; set; } = new();
    }

    public Dictionary<string, DocEntry> GetIndex()
    {
        lock (_lock)
        {
            if (_index is not null)
                return _index;

            var existing = _product.ChmFiles
                .Select(name => System.IO.Path.Combine(_installDir, name))
                .Where(File.Exists)
                .ToList();

            if (existing.Count == 0)
                throw new FileNotFoundException($"No CHM help files found in {_installDir}");

            var meta = existing
                .Select(p => new ChmMeta { Path = p, MtimeTicks = File.GetLastWriteTimeUtc(p).Ticks })
                .ToList();

            if (File.Exists(_indexPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(_indexPath), JsonOpts);
                    if (loaded is not null && MetaEquals(loaded.Chms, meta))
                    {
                        _index = loaded.Entries;
                        return _index;
                    }
                }
                catch
                {
                    // Rebuild on corrupt cache
                }
            }

            _index = BuildIndex(existing, meta);
            return _index;
        }
    }

    private static bool MetaEquals(List<ChmMeta> a, List<ChmMeta> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Path, b[i].Path, StringComparison.OrdinalIgnoreCase) ||
                a[i].MtimeTicks != b[i].MtimeTicks)
                return false;
        }
        return true;
    }

    internal static void WaitForExtraction(Process process, TimeSpan timeout, CancellationToken token)
    {
        try
        {
            process.WaitForExitAsync(token).WaitAsync(timeout, token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            process.WaitForExit(2000);
            if (ex is TimeoutException)
                throw new TimeoutException($"CHM extraction exceeded {timeout.TotalSeconds}s.", ex);
            throw;
        }
        if (process.ExitCode != 0)
            throw new IOException($"CHM extraction failed with exit code {process.ExitCode}.");
    }

    private Dictionary<string, DocEntry> BuildIndex(List<string> chms, List<ChmMeta> meta)
    {
        if (Directory.Exists(_docsDir))
            Directory.Delete(_docsDir, recursive: true);

        Directory.CreateDirectory(_cacheDir);
        var entries = new Dictionary<string, DocEntry>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < chms.Count; i++)
        {
            var subDir = System.IO.Path.Combine(_docsDir, i.ToString());
            Directory.CreateDirectory(subDir);
            var copy = System.IO.Path.Combine(_cacheDir, "oapi.chm");
            File.Copy(chms[i], copy, overwrite: true);

            var psi = new ProcessStartInfo
            {
                FileName = "hh.exe",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-decompile");
            psi.ArgumentList.Add(subDir);
            psi.ArgumentList.Add(copy);
            StaExecutor.Token.ThrowIfCancellationRequested();
            using var proc = Process.Start(psi) ?? throw new IOException("Could not start hh.exe.");
            WaitForExtraction(proc, TimeSpan.FromSeconds(120), StaExecutor.Token);

            foreach (var file in Directory.EnumerateFiles(subDir, "*.htm", SearchOption.AllDirectories))
            {
                StaExecutor.Token.ThrowIfCancellationRequested();
                var page = File.ReadAllText(file);
                var topic = System.IO.Path.GetRelativePath(_docsDir, file);
                var entry = page.Contains("Microsoft.Help.Id", StringComparison.Ordinal)
                    ? ParseSandcastle(page, topic)
                    : ParseClassic(page, topic);

                if (entry is not null && !entries.ContainsKey(entry.Key))
                    entries[entry.Key] = entry;
            }
        }

        if (entries.Count > 0)
        {
            var indexFile = new IndexFile { Chms = meta, Entries = entries };
            File.WriteAllText(_indexPath, JsonSerializer.Serialize(indexFile));
        }
        return entries;
    }

    private static string HtmlToText(string fragment)
    {
        fragment = Regex.Replace(fragment, @"<(script|style).*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        fragment = Regex.Replace(fragment, @"<br\s*/?>|</p>|</tr>|</li>|</h\d>|</dd>", "\n", RegexOptions.IgnoreCase);
        fragment = WebUtility.HtmlDecode(Regex.Replace(fragment, @"<[^>]+>", ""));
        fragment = fragment.Replace('\u00A0', ' ').Replace('\uFFFD', ' ');
        var lines = fragment.Split('\n')
            .Select(ln => Regex.Replace(ln, @"[ \t]+", " ").Trim())
            .Where(ln => ln.Length > 0);
        return string.Join('\n', lines);
    }

    private static string ClassicSection(string page, string title)
    {
        var m = Regex.Match(page, @"<h2>\s*" + Regex.Escape(title) + @"\s*</h2>(.*?)(?=<h2>|</body>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? HtmlToText(m.Groups[1].Value) : "";
    }

    private static Dictionary<string, string> ClassicParameters(string page)
    {
        var m = Regex.Match(page, @"<h2>\s*Parameters\s*</h2>(.*?)(?=<h2>|</body>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var result = new Dictionary<string, string>();
        if (!m.Success) return result;

        string? current = null;
        foreach (Match pm in Regex.Matches(m.Groups[1].Value, @"<p class=""(\w+)""[^>]*>(.*?)</p>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var cls = pm.Groups[1].Value;
            var txt = HtmlToText(pm.Groups[2].Value);
            if (cls == "ParameterName")
            {
                current = txt;
                result[current] = "";
            }
            else if (current is not null)
            {
                result[current] = (result[current] + "\n" + txt).Trim();
            }
        }
        return result;
    }

    private static DocEntry? ParseClassic(string page, string topic)
    {
        var syntax = ClassicSection(page, "Syntax").Split('\n')[0].Trim();
        if (string.IsNullOrEmpty(syntax)) return null;

        var path = Regex.Replace(syntax, @"^SapObject\.SapModel\.?", "");
        path = Regex.Replace(path, @"^cDatabaseTables", "DatabaseTables");
        var finalPath = string.IsNullOrEmpty(path) ? syntax : path;
        var ex = ClassicSection(page, "VBA Example");

        return new DocEntry
        {
            Key = finalPath.ToLowerInvariant(),
            Path = finalPath,
            Topic = topic,
            Signature = ClassicSection(page, "VB6 Procedure"),
            Parameters = ClassicParameters(page),
            Remarks = ClassicSection(page, "Remarks"),
            Example = ex.Length > 4000 ? ex[..4000] : ex,
            ReleaseNotes = ClassicSection(page, "Release Notes")
        };
    }

    private static string SandcastleRegion(string page, string title)
    {
        var m = Regex.Match(page,
            @">" + Regex.Escape(title) + @"</span></div><div id=""\w+"" class=""collapsibleSection"">(.*?)(?=<div class=""collapsibleAreaRegion""|<div id=""pageFooter""|$)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static DocEntry? ParseSandcastle(string page, string topic)
    {
        var t = Regex.Match(page, @"<title>\s*(\w+)\.(\w+) Method\b", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!t.Success) return null;

        var cls = t.Groups[1].Value;
        var method = t.Groups[2].Value;
        var desc = Regex.Match(page, @"<meta name=""Description"" content=""([^""]*)""", RegexOptions.IgnoreCase);
        var pre = Regex.Match(page, @"<pre[^>]*>(.*?)</pre>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var syntax = SandcastleRegion(page, "Syntax");

        var parameters = new Dictionary<string, string>();
        foreach (Match pm in Regex.Matches(syntax, @"<dt><span class=""parameter"">(\w+)</span></dt><dd>(.*?)</dd>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var body = Regex.Replace(HtmlToText(pm.Groups[2].Value), @"^Type:[^\n]*\n?", "").Trim();
            parameters[pm.Groups[1].Value] = body;
        }

        var ret = Regex.Match(syntax, @"Return Value</h4>(.*?)</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var exampleSec = SandcastleRegion(page, "Examples");
        var exPre = Regex.Match(exampleSec, @"<pre[^>]*>(.*?)</pre>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var exText = exPre.Success ? HtmlToText(exPre.Groups[1].Value) : "";

        var descText = desc.Success ? WebUtility.HtmlDecode(desc.Groups[1].Value).Trim() : "";
        var remarksText = HtmlToText(SandcastleRegion(page, "Remarks"));
        var combinedRemarks = string.Join("\n", new[] { descText, remarksText }.Where(s => s.Length > 0));

        return new DocEntry
        {
            Key = $"{cls}.{method}".ToLowerInvariant(),
            Path = $"{cls}.{method}",
            Class = cls,
            Method = method,
            Topic = topic,
            Signature = pre.Success ? HtmlToText(pre.Groups[1].Value) : "",
            Parameters = parameters,
            Returns = ret.Success ? HtmlToText(ret.Groups[1].Value) : "",
            Remarks = combinedRemarks,
            Example = exText.Length > 4000 ? exText[..4000] : exText
        };
    }

    public DocEntry? Lookup(string path, string? iface = null)
    {
        var entries = GetIndex();
        var key = Regex.Replace(path.Trim(), @"^(SapObject\.)?(SapModel\.)?", "", RegexOptions.IgnoreCase).ToLowerInvariant();
        var tail = key.Split('.')[^1];

        if (entries.TryGetValue(key, out var hit))
            return hit;
        if (!string.IsNullOrEmpty(iface) && entries.TryGetValue($"{iface}.{tail}".ToLowerInvariant(), out hit))
            return hit;

        var tailHits = entries.Values.Where(e => e.Key.Split('.')[^1] == tail).Take(2).ToList();
        return tailHits.Count == 1 ? tailHits[0] : null;
    }

    public List<Dictionary<string, string>> Search(string query, int limit = 20, Dictionary<string, string>? classMap = null)
    {
        var words = Regex.Split(query.ToLowerInvariant(), @"\W+").Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return [];

        var scored = new List<(int Score, DocEntry Entry)>();
        foreach (var (key, entry) in GetIndex())
        {
            var body = (entry.Remarks + " " + string.Join(' ', entry.Parameters.Keys)).ToLowerInvariant();
            bool allMatch = true;
            int score = 0;
            foreach (var w in words)
            {
                bool inKey = key.Contains(w, StringComparison.Ordinal);
                int count = CountOccurrences(body, w);
                if (!inKey && count == 0)
                {
                    allMatch = false;
                    break;
                }
                score += (inKey ? 5 : 0) + count;
            }
            if (allMatch && score > 0)
                scored.Add((score, entry));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var hits = new List<Dictionary<string, string>>();

        foreach (var (_, e) in scored.Take(limit))
        {
            var p = e.Path;
            if (classMap is not null && !string.IsNullOrEmpty(e.Class) && classMap.TryGetValue(e.Class, out var prefix))
                p = string.IsNullOrEmpty(prefix) ? (e.Method ?? p) : $"{prefix}.{e.Method}";

            hits.Add(new Dictionary<string, string>
            {
                ["path"] = p,
                ["signature"] = e.Signature.Length > 300 ? e.Signature[..300] : e.Signature,
                ["summary"] = e.Remarks.Length > 300 ? e.Remarks[..300] : e.Remarks
            });
        }
        return hits;
    }

    private static int CountOccurrences(string text, string word)
    {
        int count = 0, idx = 0;
        while ((idx = text.IndexOf(word, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += word.Length;
        }
        return count;
    }

    public List<Dictionary<string, string>> ListManuals(string? contains = null)
    {
        var xmlPath = System.IO.Path.Combine(_installDir, "Manuals", "BridgeDocs.xml");
        if (!File.Exists(xmlPath))
            return [];

        var doc = XDocument.Load(xmlPath);
        var manualsDir = System.IO.Path.Combine(_installDir, "Manuals");
        var list = new List<Dictionary<string, string>>();

        foreach (var folder in doc.Descendants("Folder"))
        {
            var category = folder.Attribute("name")?.Value ?? "";
            foreach (var item in folder.Elements("Document"))
            {
                var name = item.Attribute("name")?.Value ?? "";
                var relPath = item.Attribute("relPath")?.Value ?? "";
                var desc = item.Attribute("description")?.Value ?? "";
                var fullPath = System.IO.Path.Combine(manualsDir, relPath);

                if (!string.IsNullOrWhiteSpace(contains))
                {
                    var q = contains.Trim();
                    if (!category.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains(q, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                list.Add(new Dictionary<string, string>
                {
                    ["category"] = category,
                    ["name"] = name,
                    ["path"] = fullPath,
                    ["exists"] = File.Exists(fullPath).ToString().ToLowerInvariant(),
                    ["description"] = desc
                });
            }
        }
        return list;
    }
}
