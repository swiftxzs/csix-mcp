using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

internal static class TableExport
{
    // CSI does not quote fields. Commas also occur in units and localized numbers.
    // Use a separator that model text cannot reasonably contain and check every row width.
    internal const char Separator = '\u001f';

    internal static int Write(string path, IReadOnlyList<string> fields, IEnumerable<IEnumerable<string>> rows)
    {
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Provide an unused .csv path");
        if (File.Exists(path)) throw new ArgumentException("Provide an unused .csv path");
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var pending = Path.Combine(folder ?? "", $".csix-{Guid.NewGuid():N}.tmp");
        int count = 0;
        try
        {
            using (var writer = new StreamWriter(File.Open(pending, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(true)))
            {
                writer.WriteLine(string.Join(",", fields.Select(CsiBridgeTools.CsvEscape)));
                foreach (var row in rows)
                {
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    writer.WriteLine(string.Join(",", row.Select(CsiBridgeTools.CsvEscape)));
                    count++;
                }
            }
            StaExecutor.Token.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: false);
            return count;
        }
        finally { File.Delete(pending); }
    }

    internal static string Text(object? value) => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    internal static IEnumerable<string[]> Read(TextReader reader, int width)
    {
        while (reader.ReadLine() is string line)
        {
            var cells = line.Split(Separator);
            if (cells.Length != width) throw new InvalidDataException("Ambiguous native row");
            yield return cells;
        }
    }

    /// <summary>Returns null when the native file cannot be parsed without ambiguity.</summary>
    internal static Row? Native(CsiBridgeCom com, string key, List<string>? fields, string group, JsonObject? filter, int preview, string path)
    {
        if (File.Exists(path) || !string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Provide an unused .csv path");
        string raw = Path.Combine(Path.GetTempPath(), $"csix-{Guid.NewGuid():N}.txt");
        try
        {
            var call = com.Invoke("DatabaseTables.GetTableForDisplayCSVFile", new Row
            {
                ["TableKey"] = key, ["FieldKeyList"] = (fields is { Count: > 0 } ? fields : [""]).ToArray(),
                ["GroupName"] = group, ["csvFilePath"] = raw, ["sepChar"] = Separator.ToString()
            });
            if (call.Ret is not 0 || !File.Exists(raw)) return null;
            return FromNative(raw, filter, preview, path, header =>
            {
                var info = com.Checked("DatabaseTables.GetAllFieldsInTable", new Row { ["TableKey"] = key }).Outputs;
                return Keys(header, CsiBridgeCom.RowsFromColumns(info, CsiBridgeCom.CountKey(info))
                    .Select(r => (Text(r.GetValueOrDefault("FieldKey")), Text(r.GetValueOrDefault("FieldName")))).ToArray());
            });
        }
        finally { StaExecutor.Cleanup(() => File.Delete(raw)); }
    }

    // ETABS writes display headings while the array API returns field keys.
    internal static string[]? Keys(string[] header, (string Key, string Name)[] fields)
    {
        var result = header.Select(h => fields.Any(f => f.Key == h) ? h
            : fields.Where(f => f.Name == h).ToArray() is [var only] ? only.Key : "").ToArray();
        return result.Contains("") ? null : result;
    }

    internal static Row? FromNative(string raw, JsonObject? filter, int preview, string path, Func<string[], string[]?>? names = null)
    {
        try
        {
            using var reader = new StreamReader(raw, new UTF8Encoding(false, true));
            var header = reader.ReadLine()?.Split(Separator);
            // A line break inside a one-column table would look like another row.
            if (header is { Length: > 1 } && names != null) header = names(header);
            if (header is not { Length: > 1 } || header.Any(string.IsNullOrWhiteSpace) || header.Distinct().Count() != header.Length) return null;
            var tests = (filter ?? []).Select(p => (Column: Array.FindIndex(header, h => h.Equals(p.Key, StringComparison.OrdinalIgnoreCase)),
                Value: p.Value?.ToString() ?? "")).ToArray();
            if (tests.Any(t => t.Column < 0)) throw new ArgumentException("Unknown filter column");
            var first = new List<Row>();
            IEnumerable<string[]> Rows()
            {
                foreach (var cells in Read(reader, header.Length))
                {
                    if (!tests.All(t => cells[t.Column].Equals(t.Value, StringComparison.OrdinalIgnoreCase))) continue;
                    if (first.Count < preview)
                        first.Add(header.Zip(cells).ToDictionary(p => p.First, p => (object?)p.Second));
                    yield return cells;
                }
            }
            int count = Write(path, header, Rows());
            return Summary(count, first, path, "native-stream");
        }
        catch (Exception e) when (e is InvalidDataException or DecoderFallbackException) { return null; }
    }

    internal static Row Summary(int count, List<Row> rows, string path, string method) => new()
    {
        ["count"] = count, ["csv_path"] = path, ["export_method"] = method, ["total_rows"] = count,
        ["returned_rows"] = rows.Count, ["next_cursor"] = count > rows.Count ? rows.Count : null,
        ["rows"] = rows, ["truncated"] = count > rows.Count
    };
}
