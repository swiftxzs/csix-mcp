using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

internal static class BridgeEvidence
{
    internal record Stamp(string Extension, long Bytes, string Sha256);
    internal record Identity(string Bridge, string Build, string Code, string Units);
    internal record Receipt(string Path, Stamp[] Files);
    static void Require(bool ok, string error)
    {
        if (!ok) throw new CsiError(error, CsiErrorCode.VERIFICATION_FAILED);
    }

    internal static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static Stamp[] Inventory(string path)
    {
        var files = new List<Stamp>();
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!))
        {
            if (!string.Equals(Path.GetFileNameWithoutExtension(path), Path.GetFileNameWithoutExtension(file),
                StringComparison.OrdinalIgnoreCase)) continue;
            string ext = Path.GetExtension(file).ToUpperInvariant();
            if (!Regex.IsMatch(ext, @"^\.(BDB|MSH|K_[0-9A-Z]+|Y[0-9_$]*)\z")) continue;
            StaExecutor.Token.ThrowIfCancellationRequested();
            var info = new FileInfo(file);
            Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint), $"Linked input {file}");
            files.Add(new(ext, info.Length, Hash(file)));
        }
        foreach (string ext in new[] { ".BDB", ".Y_" })
            Require(files.Any(f => f.Extension == ext && f.Bytes > 0), $"Missing or empty {ext}. Run analysis and save in place.");
        return files.OrderBy(f => f.Extension, StringComparer.Ordinal).ToArray();
    }

    internal static void Verify(string path, Stamp[] expected)
    {
        var actual = Inventory(path);
        var changed = expected.Except(actual).Concat(actual.Except(expected)).Select(f => f.Extension).Distinct().ToArray();
        Require(changed.Length == 0, $"Changed analysis or model files: {string.Join(", ", changed)}");
    }

    internal static void Copy(string path, string target, Stamp[] files, Action<string, string>? copyFile = null)
    {
        copyFile ??= File.Copy;
        Verify(path, files);
        foreach (var f in files)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            copyFile(Path.ChangeExtension(path, f.Extension), Path.ChangeExtension(target, f.Extension));
        }
        Verify(target, files);
        copyFile ??= File.Copy;
        Verify(path, files);
    }

    internal static void CheckIdentity(Identity expected, Identity actual) =>
        Require(actual == expected, $"Expected {expected}, reopened {actual}");

    internal static void CheckOutput(string path, DateTime modified, Stamp[] prepared) =>
        Require(File.Exists(path) && File.GetLastWriteTimeUtc(path) != modified &&
            Hash(path) != prepared.Single(f => f.Extension == ".BDB").Sha256, $"Unchanged design output {Path.GetFileName(path)}");

    internal static Identity Read(CsiBridgeCom c, string? name = null)
    {
        var bridges = Engineering.Names(c, "BridgeModeler_1.BridgeObject.GetNameList");
        string bridge = bridges.Single(b => name == null || b == name);
        string? code = c.Checked("BridgeDesign.GetCodeSuper").Outputs.Values.OfType<string>().FirstOrDefault();
        string? units = c.GetPresentUnitsName();
        string? build = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(c.InstallDir, "CSiBridge.exe")).FileVersion;
        Require(!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(units) && !string.IsNullOrWhiteSpace(build),
            "Unknown design code, units or build.");
        return new(bridge, build!, code!, units!);
    }

    internal static void ValidateRows(string bridge, Dictionary<string, List<Row>> tables)
    {
        var girders = new Dictionary<string, HashSet<string>>();
        var seen = new HashSet<(string, string, string, string, string, string, string)>();
        foreach (var (key, rows) in tables)
        {
            if (key == "status") continue;
            bool shear = key.EndsWith("Shear-Result", StringComparison.Ordinal);
            bool stress = key.EndsWith("Stress", StringComparison.Ordinal);
            bool precast = key.EndsWith("PCCompStress", StringComparison.Ordinal);
            string[] fields = shear ? ["Vu", "Mu", "Nu", "Vr", "DCRatio"] :
                stress ? ["StressMax", "StressMin"] : ["DemandMax", "DemandMin", "ResistPos", "ResistNeg"];
            var points = new Dictionary<(string, string), HashSet<(string Part, string Point)>>();
            var expectedPoints = (from part in precast ? new[] { "Beam", "Slab" } : new[] { "" }
                                  from face in new[] { "Top", "Bottom" }
                                  from position in new[] { "Left", "Right", part switch
                                      { "Beam" => "Center", "Slab" => "at Beam Center", _ => "Mid" } }
                                  select (part, face + " " + position)).ToHashSet();
            foreach (var row in rows)
            {
                string Get(string field)
                {
                    string value = row.GetValueOrDefault(field)?.ToString()?.Trim() ?? "";
                    Require(value.Length > 0, $"{key}: missing {field}");
                    return value;
                }
                string station = Get("Station"), side = Get("Location"), girder = Get("Girder");
                string context = $"{key} {station} {side} {girder}";
                Require(Get("BridgeObj") == bridge, $"Wrong bridge at {context}");
                foreach (var field in fields)
                    Require(double.TryParse(Get(field).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double n) && double.IsFinite(n), $"Invalid {field} at {context}");
                // Single-valued shear combinations can have an explicit null Step.
                Require(!shear || row.ContainsKey("Step"), $"Missing Step column at {context}");
                var identity = (key, station, side, girder, shear ? Get("DSet") : precast ? Get("GirderPart") : "",
                    shear ? Get("Combo") : stress ? Get("Point") : "", shear ? row["Step"]?.ToString()?.Trim() ?? "" : "");
                Require(seen.Add(identity), $"Duplicate result at {context}");
                string group = $"{key} {station} {side}";
                if (!girders.TryGetValue(group, out var names)) girders[group] = names = new();
                names.Add(girder);
                if (stress)
                {
                    if (!points.TryGetValue((group, girder), out var set)) points[(group, girder)] = set = new();
                    set.Add((identity.Item5, identity.Item6));
                }
            }
            foreach (var (location, found) in points)
                Require(found.SetEquals(expectedPoints), $"Incomplete stress points at {location}");
        }
        var expected = girders.Values.SelectMany(g => g).ToHashSet();
        Require(expected.Count != 0, "Missing numerical results");
        foreach (var (group, names) in girders)
            Require(names.SetEquals(expected), $"Missing girder at {group}: {string.Join(", ", expected.Except(names))}");
    }
}
