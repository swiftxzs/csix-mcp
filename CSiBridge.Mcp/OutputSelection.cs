namespace CSiBridge.Mcp;

// CSI output filters are mutable model-wide state, even for read-only requests.
internal sealed class OutputSelection : IDisposable
{
    readonly CsiBridgeCom com;
    readonly List<string> cases = [], combos = [];
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;

    OutputSelection(CsiBridgeCom com) => this.com = com;

    internal static OutputSelection? Use(CsiBridgeCom com, List<string>? cases, List<string>? combos)
    {
        if (cases is not { Count: > 0 } && combos is not { Count: > 0 }) return null;
        var saved = new OutputSelection(com);
        var knownCases = Engineering.Names(com, "LoadCases.GetNameList");
        var knownCombos = Engineering.Names(com, "RespCombo.GetNameList");
        foreach (var name in (cases ?? []).Except(knownCases, CI).Concat((combos ?? []).Except(knownCombos, CI)))
            throw new ArgumentException("Unknown case or combination: " + name);
        foreach (var name in knownCases)
            if (Selected("Case", name)) saved.cases.Add(name);
        foreach (var name in knownCombos)
            if (Selected("Combo", name)) saved.combos.Add(name);
        try { saved.Apply(cases ?? [], combos ?? []); }
        catch { saved.Dispose(); throw; }
        return saved;

        bool Selected(string kind, string name)
        {
            var fields = com.Checked($"Results.Setup.Get{kind}SelectedForOutput", new object?[] { name }).Outputs;
            return fields.Values.OfType<bool>().Single();
        }
    }

    void Apply(IEnumerable<string> selectedCases, IEnumerable<string> selectedCombos)
    {
        com.Checked("Results.Setup.DeselectAllCasesAndCombosForOutput");
        foreach (var name in selectedCases)
            com.Checked("Results.Setup.SetCaseSelectedForOutput", new Dictionary<string, object?> { ["Name"] = name });
        foreach (var name in selectedCombos)
            com.Checked("Results.Setup.SetComboSelectedForOutput", new Dictionary<string, object?> { ["Name"] = name });
    }

    public void Dispose() => StaExecutor.Cleanup(() => Apply(cases, combos));
}

// Display-table filters are independent of Results.Setup.
internal sealed class TableSelection : IDisposable
{
    readonly CsiBridgeCom com;
    readonly string kind;
    readonly string[] previous;

    TableSelection(CsiBridgeCom com, string kind)
    {
        this.com = com;
        this.kind = kind;
        var raw = com.Checked($"DatabaseTables.GetLoad{kind}SelectedForDisplay").Outputs;
        var count = raw.Values.OfType<int>().Single();
        var names = raw.Values.OfType<List<object?>>().SingleOrDefault() ?? [];
        // Some CSI versions use a single blank sentinel for an empty list.
        if (count == 0 && names is [null or ""]) names = [];
        if (count != names.Count || names.Any(x => x is not string s || string.IsNullOrWhiteSpace(s)))
            throw new InvalidDataException($"Cannot snapshot {kind} display filter ({count} selected, {names.Count} entries)");
        previous = names.Cast<string>().ToArray();
    }

    internal static TableSelection? Use(CsiBridgeCom com, string kind, List<string>? selected)
    {
        if (selected == null) return null;
        var scope = new TableSelection(com, kind);
        try { scope.Set(selected.ToArray()); }
        catch { scope.Dispose(); throw; }
        return scope;
    }

    void Set(string[] names) =>
        com.Checked($"DatabaseTables.SetLoad{kind}SelectedForDisplay", new object?[] { names });

    public void Dispose() => StaExecutor.Cleanup(() => Set(previous));
}
