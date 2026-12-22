using System.Text.Json;
using System.Text.RegularExpressions;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

/// <summary>
/// Reuses raw results only while this gateway controls a hidden, locked session whose analysis it ran.
/// Anything a desktop user or another client could have changed is read again.
/// </summary>
internal sealed class ResultCache(int maxCells = 2_000_000)
{
    readonly Dictionary<string, (Row Data, int Cells)> entries = new(StringComparer.Ordinal);
    readonly Queue<string> order = new();
    int cells;

    internal int Count => entries.Count;

    internal static string? Bypass(bool hidden, bool locked, bool analyzed, string? file, string? units,
        List<string>? cases, List<string>? combos, string scope, string name)
    {
        if (!hidden) return "Session can be changed outside the gateway";
        if (!locked || !analyzed) return "No verified analysis for this revision";
        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(units)) return "Unknown model file or units";
        // Combinations and group membership remain editable on a locked model.
        if (cases is not { Count: > 0 } || combos is { Count: > 0 }) return "Select explicit cases without combinations";
        if (scope is not ("Object" or "Element") && !(scope == "Group" && name.Equals("All", StringComparison.OrdinalIgnoreCase)))
            return "Group or selection contents are not verified";
        return null;
    }

    // Analysis output is rewritten on every run, including one started outside the gateway.
    internal static string? Stamp(string model)
    {
        try
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(model)!);
            var stem = Path.GetFileNameWithoutExtension(model);
            var files = folder.EnumerateFiles().Where(f => Path.GetFileNameWithoutExtension(f.Name).Equals(stem, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(f.Extension, @"^\.(MSH|K_[0-9A-Z]+|Y[0-9A-Z_$]*)\z", RegexOptions.IgnoreCase))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => $"{f.Name.ToUpperInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}").ToArray();
            return files.Length == 0 ? null : string.Join(';', files);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string Key(params object?[] parts) => JsonSerializer.Serialize(parts);

    internal bool TryGet(string key, out Row data)
    {
        bool hit = entries.TryGetValue(key, out var entry);
        data = entry.Data;
        return hit;
    }

    internal void Add(string key, Row data)
    {
        int size = data.Values.OfType<List<object?>>().Sum(v => v.Count);
        if (size > maxCells / 4 || entries.ContainsKey(key)) return;
        while (cells + size > maxCells || entries.Count >= 64)
        {
            var oldest = order.Dequeue();
            cells -= entries[oldest].Cells;
            entries.Remove(oldest);
        }
        entries.Add(key, (data, size));
        order.Enqueue(key);
        cells += size;
    }

    internal void Clear()
    {
        entries.Clear();
        order.Clear();
        cells = 0;
    }

    internal static Row Read(CsiBridgeCom com, string function, string name, string scope, List<string>? cases, List<string>? combos,
        bool enabled, Func<Row> load, out object info)
    {
        string? file = null, units = null, stamp = null;
        string? reason = enabled ? null : "Disabled by use_cache";
        if (reason == null)
        {
            // Cheap session checks first. Attached sessions make no additional CSI calls.
            reason = com.HiddenHere ? null : Bypass(false, false, false, null, null, null, null, "", "");
            if (reason == null)
            {
                file = com.ModelFile();
                units = com.GetPresentUnitsName();
                reason = Bypass(true, com.IsModelLocked(), com.AnalyzedRevision == com.ModelRevision, file, units, cases, combos, scope, name);
            }
            if (reason == null && (stamp = Stamp(file!)) == null) reason = "No analysis files to verify";
        }
        if (reason != null)
        {
            info = new { status = "bypassed", reason };
            return load();
        }
        string key = Key(com.ModelSession, com.ModelRevision, com.AnalyzedRevision, com.ProductBuild, file, units, stamp, function, name, scope, cases);
        if (com.Results.TryGet(key, out var hit))
        {
            info = new { status = "hit", reason = (string?)null };
            return hit;
        }
        var data = load();
        // Store only if nothing moved while CSI was reading.
        bool stable = Stamp(file!) == stamp && com.IsModelLocked() && com.GetPresentUnitsName() == units;
        if (stable) com.Results.Add(key, data);
        info = new { status = "miss", reason = stable ? null : "Analysis changed during the read" };
        return data;
    }
}
