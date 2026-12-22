using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CSiBridge.Mcp;

internal static class BridgeControls
{
    internal record Location(string Table, string Request, string Station, string Side, string Girder,
        string Part, string Point, string Field);
    internal record Record(int Batch, string File, int Row, string Set, string Combo, string Step, double Value,
        Dictionary<string,double> Associated);
    internal static string Text(JsonNode row, string key) => ((string?)row[key])?.Trim() ?? "";
    internal static double Value(JsonNode row, string key) =>
        double.TryParse(Text(row,key).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) ? value : throw new InvalidDataException($"Missing or invalid {key}");

    internal static Dictionary<Location,List<Record>> Read(IEnumerable<(int batch,string file)> files, JsonNode evidence,JsonArray? plan=null)
    {
        var groups = new Dictionary<Location,List<Record>>();
        foreach (var (batch,file) in files)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var bytes=File.ReadAllBytes(file);
            if (batch>0)
            {
                var expected=(string?)plan![batch-1]!["verification"]?["results_sha256"];
                if (expected==null || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=expected)
                    throw new InvalidDataException($"Unverified or changed results for batch {batch}");
            }
            var json = JsonNode.Parse(bytes)!;
            if ((int?)json["schema_version"] != 2 || !JsonNode.DeepEquals(json["evidence"]?["source"],evidence))
                throw new InvalidDataException("Different source, units, plan or schema");
            if(batch==0 && json["evidence"]?["reference"]==null)
                throw new InvalidDataException("Expected uninterrupted evidence");
            var assignments=batch==0?evidence["demands"]:plan![batch-1]!["assignments"];
            if (batch!=0 && ((int?)json["evidence"]?["batch"]!=batch ||
                !JsonNode.DeepEquals(assignments,json["evidence"]?["assignments"])))
                throw new InvalidDataException("Batch assignments changed");
            var selected=assignments!.Deserialize<BridgeBatches.Demand[]>()!;
            var graph=evidence["members"]!.Deserialize<BridgeBatches.Member[]>()!;
            var allowed=selected.ToDictionary(d=>(d.Request,d.Set),d=>BridgeBatches.Plan([d],graph,1).Single().Keep);
            var tables = json["tables"]!.AsObject();
            var scope = BridgeBatches.ReadScope(evidence);
            var types = evidence["types"]!.Deserialize<Dictionary<string,string>>()!;
            var parsed = tables.Deserialize<Dictionary<string,List<Dictionary<string,object?>>>>()!;
            if (batch>0 && plan![batch-1]!["verification"]?["verified"]?["rows"] is JsonObject counts &&
                (counts.Count!=parsed.Count || parsed.Any(pair=>(int?)counts[pair.Key]!=pair.Value.Count)))
                throw new InvalidDataException($"Batch {batch} table counts changed");
            BridgeBatches.ValidateCoverage(parsed["status"],scope,evidence["cuts"]!.Deserialize<HashSet<BridgeBatches.Cut>>()!);
            if (tables.Count != types.Count + 1) throw new InvalidDataException("Incomplete table set");
            BridgeEvidence.ValidateRows((string)evidence["identity"]!["Bridge"]!,parsed);
            foreach (var (table, data) in tables)
            {
                if (table == "status") continue;
                var request = types.Single(pair => table.EndsWith(" - "+pair.Value.Replace("CTBeam","ConcTBeam")
                    .Replace("Shear","Shear-Result"),StringComparison.Ordinal)).Key;
                BridgeBatches.ValidateCoverage(parsed[table],[request],scope[request],false);
                int row = 0;
                var shearLocations=new HashSet<(string,string,string)>();
                var flagged=new HashSet<(string,string,string)>();
                foreach (var item in data!.AsArray())
                {
                    StaExecutor.Token.ThrowIfCancellationRequested();
                    row++;
                    var r = item!;
                    void Add(string field,string suffix,params string[] associated)
                    {
                        var key = new Location(table, request, Text(r,"Station"),Text(r,"Location"),Text(r,"Girder"),
                            Text(r,"GirderPart"), Text(r,"Point"),field);
                        var set = Text(r,"DSet"+suffix);
                        var combo = Text(r,"Combo"+suffix);
                        if (!allowed.TryGetValue((request,set),out var combos) || !combos.Contains(combo)) throw new InvalidDataException($"Missing control {table} row {row}");
                        var rec = new Record(batch,batch==0?"reference/results.json":$"batch-{batch}/results.json",row,set,combo,Text(r,"Step"),Value(r,field),
                            associated.ToDictionary(x=>x,x=>Value(r,x)));
                        if (!groups.TryGetValue(key,out var entries)) groups[key] = entries = new();
                        entries.Add(rec);
                    }
                    if (table.EndsWith("Flexure",StringComparison.Ordinal))
                    {
                        Add("DemandMax","Max","ResistPos");
                        Add("DemandMin","Min","ResistNeg");
                    }
                    else if (table.EndsWith("Stress",StringComparison.Ordinal))
                    {
                        Add("StressMax","Max");
                        Add("StressMin","Min");
                    }
                    else
                    {
                        var location=(Text(r,"Station"),Text(r,"Location"),Text(r,"Girder"));
                        shearLocations.Add(location);
                        if (Text(r,"CtrlDCRatio")=="Yes")
                        {
                            flagged.Add(location);
                            Add("DCRatio","","Vu","Mu","Nu","Vr");
                        }
                    }
                }
                if (!flagged.SetEquals(shearLocations)) throw new InvalidDataException("Missing flagged shear control");
            }
        }
        return groups;
    }

    internal static Record[] Controls(string field, List<Record>? candidates)
    {
        if (candidates == null || candidates.Count == 0) return [];
        var target = field.EndsWith("Min",StringComparison.Ordinal) ? candidates.Min(x=>x.Value) : candidates.Max(x=>x.Value);
        // One trace per distinct controller. Keep repeated service assignments in the batch files.
        return candidates.Where(x=>x.Value == target).DistinctBy(x=>(x.Set,x.Combo,x.Step,JsonSerializer.Serialize(x.Associated))).ToArray();
    }
}
