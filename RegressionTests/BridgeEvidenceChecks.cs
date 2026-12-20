using CSiBridge.Mcp;
using System.Text.Json;
using Row = System.Collections.Generic.Dictionary<string, object?>;

internal static class BridgeEvidenceChecks
{
    static void Reject(Action test, string expected)
    {
        try { test(); }
        catch (CsiError ex) when (ex.Message.Contains(expected)) { return; }
        throw new Exception("Expected rejection: " + expected);
    }

    internal static void Run(string dir)
    {
        string model = Path.Combine(dir, "fixture.bdb");
        string sidecar = Path.ChangeExtension(model, ".Y_");
        File.WriteAllText(model, "source");
        Reject(() => BridgeEvidence.Inventory(model), ".Y_");
        File.WriteAllText(sidecar, "solved");
        var files = BridgeEvidence.Inventory(model);
        var copy = Path.Combine(dir, "copy.bdb");
        BridgeEvidence.Copy(model, copy, files);
        Reject(() => BridgeEvidence.CheckOutput(copy, DateTime.MinValue, files), "Unchanged");
        var identity = new BridgeEvidence.Identity("B", "27", "LRFD", "kN_m_C");
        Reject(() => BridgeEvidence.CheckIdentity(identity, identity with { Code = "other" }), "Code");
        Reject(() => BridgeEvidence.CheckIdentity(identity, identity with { Units = "kip_ft_F" }), "Units");
        var member = new BridgeBatches.Member("A", "B", "Case", "1", "Linear");
        Reject(() => BridgeBatches.ValidateMembers([member], [member with { Factor = "2" }]), "factors");
        Reject(() => BridgeEvidence.Copy(model, Path.Combine(dir, "changed.bdb"), files, (source, target) =>
        {
            File.Copy(source, target);
            if (source.EndsWith(".BDB")) File.WriteAllText(model, "mutate");
        }), ".BDB");
        File.WriteAllText(model, "source");
        File.WriteAllText(sidecar, "staled");
        Reject(() => BridgeEvidence.Verify(model, files), ".Y_");
        File.WriteAllText(copy, "edited");
        Reject(() => BridgeEvidence.Verify(copy, files), ".BDB");

        Row Frame(string girder, string station) => new()
        {
            ["Station"] = station, ["Location"] = "After", ["Girder"] = girder, ["BridgeObj"] = "B",
            ["DemandMax"] = "2,5E+02", ["DemandMin"] = "-1", ["ResistPos"] = "0", ["ResistNeg"] = "2.5"
        };
        List<Row> rows = [Frame("A","0"), Frame("B","0"), Frame("A","1")];
        void Validate() => BridgeEvidence.ValidateRows("B", new() { ["CBox2Flexure"] = rows });
        Reject(Validate, "Missing girder");
        rows.Add(Frame("B","1"));
        Validate();
        rows.Add(rows[0]);
        Reject(Validate, "Duplicate");
        rows.RemoveAt(4);
        foreach (var bad in new[] { "", "NaN", "Infinity", "1e999", "1,2.3" })
        {
            rows[0]["DemandMin"] = bad;
            Reject(Validate, "DemandMin");
        }
        DiagnosticChecks.Run(dir);
        Console.WriteLine("Bridge evidence checks passed.");
    }

    internal static void Replay(string[] folders)
    {
        foreach (var folder in folders)
        {
            var files = Directory.GetFiles(folder, "results.json", SearchOption.AllDirectories);
            if (files.Length == 0) throw new Exception("No results in " + folder);
            foreach (var file in files)
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var root = doc.RootElement;
                var tables = (root.TryGetProperty("tables", out var nested) ? nested : root)
                    .Deserialize<Dictionary<string, List<Row>>>()!;
                BridgeEvidence.ValidateRows(tables.First(t => t.Key != "status").Value.First()["BridgeObj"]!.ToString()!, tables);
            }
            Console.WriteLine($"{folder}: {files.Length} table sets passed");
        }
    }
}
