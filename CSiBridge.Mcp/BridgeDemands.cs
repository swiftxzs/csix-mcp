using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace CSiBridge.Mcp;

internal static class BridgeDemands
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static string Field(Row row, string field) => row.GetValueOrDefault(field)?.ToString()?.Trim() ?? "";

    internal static List<Row> Table(CsiBridgeCom com, string key)
    {
        var data = com.Checked("DatabaseTables.GetTableForDisplayArray", new Row
        {
            ["TableKey"] = key, ["FieldKeyList"] = new[] { "" }, ["GroupName"] = "All"
        }).Outputs;
        var fields = (CsiBridgeCom.Pick(data, "included") as List<object?>)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
        var values = CsiBridgeCom.Pick(data, "tabledata") as List<object?> ?? [];
        int count = Convert.ToInt32(CsiBridgeCom.Pick(data, "number"));
        if (count < 0 || count > 0 && fields.Count == 0 || (long)count * fields.Count != values.Count)
            throw new CsiError($"Invalid dimensions for {key}", CsiErrorCode.VERIFICATION_FAILED);
        return CsiBridgeCom.RowsFromFlat(fields, values, count);
    }

    static string[] CompositeSections(CsiBridgeCom com, string name)
    {
        var sections = Table(com, "Bridge Object Definitions 03 - Spans 1 - General")
            .Where(r => CI.Equals(Field(r, "BridgeObj"), name)).Select(r => Field(r, "BridgeSect")).ToHashSet(CI);
        sections.Remove("");
        if (sections.Count == 0) throw new CsiError($"No span sections for {name}", CsiErrorCode.VERIFICATION_FAILED);
        var tables = com.Checked("DatabaseTables.GetAvailableTables").Outputs;
        return CsiBridgeCom.RowsFromColumns(tables, CsiBridgeCom.CountKey(tables))
            .Select(r => Field(r, "TableKey"))
            .Where(k => k.StartsWith("Bridge Section Definitions ", StringComparison.Ordinal) &&
                (k.Contains("Steel") || k.Contains("PCC ") || k.Contains("Precast", StringComparison.OrdinalIgnoreCase)) && k.EndsWith("General", StringComparison.Ordinal))
            .SelectMany(k => Table(com, k)).Select(r => Field(r, "Section")).Where(sections.Contains).Distinct(CI).ToArray();
    }

    internal static string? Warning(CsiBridgeCom com, string name)
    {
        try
        {
            return CompositeSections(com, name).Length == 0 ? null :
                "Steel or precast section detected. Check staging requirements (including Mdnc/Mdc for composite steel) and consider generate_nllc=true.";
        }
        catch (CsiError e) { return "Could not check staged demand requirements: " + e.Message; }
    }

    internal static Dictionary<string, string>? Owners(CsiBridgeCom com)
    {
        try
        {
            return Engineering.Names(com, "BridgeDesign.Request.GetNameList").ToDictionary(r => r, r =>
                com.Checked("BridgeDesign.Request.GetBridgeObject", new object[] { r }).Outputs.Values.OfType<string>().FirstOrDefault() ?? "", CI);
        }
        catch (CsiError) { return null; }
    }

    internal static string? Moved(Dictionary<string, string>? before, Dictionary<string, string>? after)
    {
        if (before is null || after is null) return "Could not check whether existing design requests changed bridge. Review them before design.";
        var lost = before.Where(r => !after.TryGetValue(r.Key, out var owner) || !CI.Equals(owner, r.Value)).Select(r => $"{r.Key} (was {r.Value})").Order().ToArray();
        return lost.Length == 0 ? null : "Existing design requests were reassigned or removed: " + string.Join(", ", lost) + ". Recreate them for their original bridge if needed.";
    }

    internal static bool NeedsSteelSets(string check) =>
        check.StartsWith("StIComp", StringComparison.OrdinalIgnoreCase) ||
        check.StartsWith("StUComp", StringComparison.OrdinalIgnoreCase);

    internal static Row Inspect(CsiBridgeCom com, string name, bool validate)
    {
        var sections = CompositeSections(com, name);
        var requests = Table(com, "Bridge DesReqSuper 01 - General").Where(r => CI.Equals(Field(r, "BridgeObj"), name)).ToList();
        var sets = Table(com, "Bridge DesReqSuper 03 - Demand Sets").ToLookup(r => Field(r, "DesReqName"), CI);
        var combos = Table(com, "Combination Definitions").ToLookup(r => Field(r, "ComboName"), CI);
        var staged = new HashSet<string>(CI);
        var cases = Verification.Cases(com.Checked("Analyze.GetCaseStatus").Outputs);
        var errors = new HashSet<string>();
        var dependencies = new Dictionary<string, string[]>(CI);
        if (validate && (!com.IsModelLocked() || com.AnalyzedRevision is long revision && revision != com.ModelRevision))
            errors.Add("Run analysis after updating the model.");
        if (validate && Engineering.Names(com, "BridgeModeler_1.BridgeObject.GetBridgeObjectsWithPendingChanges").Contains(name, CI))
            errors.Add($"Update {name} before design.");
        if (requests.Count == 0) errors.Add($"No superstructure requests for {name}.");
        foreach (var request in requests)
        {
            string id = Field(request, "DesReqName");
            if (validate && !CI.Equals(Field(request, "Run"), "Yes")) errors.Add($"{id} is disabled.");
            var rows = sets[id].ToArray();
            if (rows.Length == 0) errors.Add($"{id}: missing demand sets.");
            if (NeedsSteelSets(Field(request, "CheckType")))
            {
                var steel = new HashSet<string>(CI);
                foreach (string key in new[] { "Mdnc", "Mdc" })
                {
                    var assigned = rows.Where(r => CI.Equals(Field(r, "DmndSet"), key + " Combo")).ToArray();
                    if (assigned.Length != 1 || Field(assigned[0], "Combo") == "")
                        errors.Add($"{id}: missing or ambiguous {key} combination.");
                    else if (!steel.Add(Field(assigned[0], "Combo")))
                        errors.Add($"{id}: Mdnc and Mdc reference the same combination.");
                }
            }
            foreach (var row in rows)
            {
                string combo = Field(row, "Combo"), load = Field(row, "LoadCase"), label = Field(row, "DmndSet");
                if (combo != "" && load != "") errors.Add($"{id}/{label}: ambiguous case and combination.");
                if (combo == "" && load == "") errors.Add($"{id}/{label}: missing case or combination.");
                if (load != "") CheckCase(load);
                if (combo == "" || dependencies.ContainsKey(combo)) continue;
                var leaves = Expand(combo, combos, errors);
                if (leaves.Any(r => CI.Equals(Field(r, "CaseType"), "Staged Const"))) staged.Add(combo);
                dependencies[combo] = leaves.Select(r => Field(r, "CaseName")).Distinct(CI).ToArray();
                foreach (var leaf in dependencies[combo]) CheckCase(leaf);
            }
            foreach (var row in rows.Where(r => CI.Equals(Field(r, "DmndSet"), "Mdnc Combo")))
            {
                string key = Field(row, "Combo");
                if (key == "" || !staged.Contains(key))
                    errors.Add($"{id}: Mdnc needs staged construction. Check generate_nllc and combination assignments.");
            }
        }
        return new Row { ["name"] = name, ["composite_candidates"] = sections, ["requests"] = requests,
            ["demand_sets"] = requests.SelectMany(r => sets[Field(r, "DesReqName")]).ToArray(),
            ["combination_cases"] = dependencies, ["issues"] = errors, ["can_proceed"] = errors.Count == 0 };

        void CheckCase(string item)
        {
            if (!cases.TryGetValue(item, out int status)) errors.Add($"Missing case: {item}.");
            else if (validate && status != 4) errors.Add($"Unfinished case: {item} (status {status}).");
        }
    }

    internal static List<Row> Expand(string root, ILookup<string, Row> combos, HashSet<string> errors)
    {
        var leaves = new List<Row>();
        var visiting = new HashSet<string>(CI);
        var seen = new HashSet<string>(CI);
        Visit(root);
        return leaves;

        void Visit(string key)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            if (seen.Contains(key)) return;
            if (visiting.Count >= 64 || !visiting.Add(key)) { errors.Add($"Cyclic or deep combination: {key}."); return; }
            if (!combos.Contains(key)) errors.Add($"Missing or empty combination: {key}.");
            foreach (var row in combos[key])
            {
                string item = Field(row, "CaseName");
                if (item == "" || !double.TryParse(Field(row, "ScaleFactor").Replace(',', '.'),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                    out double factor) || !double.IsFinite(factor) || factor == 0)
                {
                    errors.Add($"Invalid member or factor: {key}/{item}.");
                    continue;
                }
                if (Field(row, "CaseType").Contains("Combo", StringComparison.OrdinalIgnoreCase) ||
                    CI.Equals(Field(row, "CaseType"), "Combination")) Visit(item);
                else leaves.Add(row);
            }
            visiting.Remove(key);
            seen.Add(key);
        }
    }
}
