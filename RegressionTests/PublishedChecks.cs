using System.Diagnostics;
using System.Text.Json;
using CSiBridge.Mcp;

internal static class PublishedChecks
{
    internal record Check(string Case, string Object, double? Station, string Field, string Units, double Expected,
        double? Actual, double? Error, double AbsoluteTolerance, double RelativeTolerance, string Outcome, int Page);

    internal static Check Compare(string load, string obj, double? station, string field, string units, double expected,
        double? measured, int digits, int page, double relative = 0)
    {
        if (!double.IsFinite(expected) || digits is < 0 or > 12 || !double.IsFinite(relative) || relative < 0)
            throw new ArgumentException("Invalid comparison policy");
        double absolute = .5 * Math.Pow(10, -digits);
        double? actual = measured is double x && double.IsFinite(x) ? x : null;
        double? error = actual.HasValue ? Math.Abs(expected - actual.Value) : null;
        if (error.HasValue && !double.IsFinite(error.Value) || !double.IsFinite(absolute+relative*Math.Abs(expected)))
            throw new ArgumentException("Overflow in comparison");
        return new(load, obj, station, field, units, expected, actual, error, absolute, relative,
            error == null ? "unverified" : error <= absolute + relative * Math.Abs(expected) ? "matched" : "mismatched", page);
    }

    internal static async Task Run(ProductConfig product, string destination, bool supplemental = false)
    {
        using var c = new CsiBridgeCom(product);
        var example = product.IsEtabs ? (supplemental ? "Example 02" : "Example 01") :
            (supplemental ? "Example 1-005a" : "Example 1-001");
        var manual = product.IsEtabs ? example + ".pdf" : supplemental ? "Frames/Problem 1-005.pdf" : "Frames/Problem 1-001.pdf";
        var settings = new Dictionary<string,object>();
        var source = Path.Combine(c.InstallDir, "Verification", "Analysis Examples", example + product.FileExt);
        var doc = Path.Combine(c.InstallDir, "Manuals", "Verification", "Analysis", manual);
        var build = FileVersionInfo.GetVersionInfo(Path.Combine(c.InstallDir, product.ProcessName + ".exe")).FileVersion!;
        var dir = Directory.CreateDirectory(Path.Combine(destination, product.Key, build, example, "rev0")).FullName;
        var modelHash = BridgeEvidence.Hash(source);
        var docHash = BridgeEvidence.Hash(doc);
        string path = Path.Combine(Directory.CreateTempSubdirectory("csix-reference-").FullName, Path.GetFileName(source));
        File.Copy(source, path);
        File.SetAttributes(path, FileAttributes.Normal);
        var checks = new List<Check>();
        await c.Sta.RunAsync(() =>
        {
            try
            {
                c.Connect("start", visible: false);
                c.Checked("File.OpenFile", new object[] { path });
                if (!StringComparer.OrdinalIgnoreCase.Equals(c.ModelFile(), path)) throw new Exception("Unexpected fixture");
                settings["input_units"]=c.GetPresentUnitsName()??throw new InvalidDataException("Unknown input units");
                settings["solver_options"]=c.Checked("Analyze.GetSolverOption_3").Outputs;
                c.Checked("SetPresentUnits", new object[] { CsiBridgeCom.Units["kip_in_F"] });
                c.Checked("Analyze.RunAnalysis");
                List<string> cases = supplemental ? (product.IsEtabs ? ["Modal", "SPEC2"] : ["1"]) : product.IsEtabs ? ["I", "II"] : ["1","2","3","4","5","6","7"];
                Verification.RequireFinished(Verification.Cases(c.Checked("Analyze.GetCaseStatus").Outputs), cases);
                if (c.GetPresentUnitsName() != "kip_in_F") throw new Exception("Wrong result units");
                using var selection = OutputSelection.Use(c, cases, null);
                List<Dictionary<string,object?>> Rows(string method)
                {
                    var output = c.Checked("Results." + method, method == "ModalPeriod" ? null : new object[] { "All", 2 }).Outputs;
                    return CsiBridgeCom.RowsFromColumns(output, CsiBridgeCom.CountKey(output));
                }
                var rows = Rows(product.IsEtabs ? "FrameForce" : supplemental ? "JointReact" : "JointDispl");
                double? Read(string load, string obj, string field, double? station = null)
                {
                    var selected = rows.Where(r => (string?)r["LoadCase"] == load && (string?)r["Obj"] == obj &&
                        (station == null || Math.Abs(Convert.ToDouble(r["ObjSta"]) - station.Value) < 1e-7)).ToArray();
                    if (selected.Length == 0 || selected.Any(r => r.GetValueOrDefault(field) is not double)) return null;
                    // ETABS emits both station sides even when Case II is continuous.
                    if (selected.Length == 2 && load == "II" && station == 108 &&
                        Equals(selected[0][field], selected[1][field])) return (double)selected[0][field]!;
                    // At the midspan point load the manual uses the right-hand shear.
                    if (selected.Length == 2 && station == 108 && load == "I")
                    {
                        if (field == "M3" && Math.Abs((double)selected[1][field]! - (double)selected[0][field]!) > 1e-7) return null;
                        return (double)selected[1][field]!;
                    }
                    return selected.Length == 1 ? (double)selected[0][field]! : null;
                }
                if (supplemental && product.IsEtabs)
                {
                    foreach (var getter in new[] { "GetDampConstant","GetModalComb","GetDirComb","GetLoads","GetModalCase" })
                        settings[getter] = c.Checked("LoadCases.ResponseSpectrum." + getter, new object[] { "SPEC2" }).Outputs;
                    settings["mode_matching"]="Modal case, one-based StepNum, no frequency sorting";
                    double[] periods = [.4414,.1575,.1090];
                    var modes = Rows("ModalPeriod");
                    for (int i = 0; i < periods.Length; i++)
                    {
                        var mode = modes.SingleOrDefault(r => (string?)r["LoadCase"] == "Modal" && Convert.ToDouble(r["StepNum"]) == i+1);
                        var period = mode?["Period"] as double?;
                        checks.Add(Compare("Modal", $"mode {i+1}", null, "Period", "s", periods[i], period, 4, 2));
                        // The manual publishes periods only. Propagate their rounding interval into lambda.
                        double Lambda(double t) => Math.Pow(2*Math.PI/t,2);
                        double expected = Lambda(periods[i]);
                        var actual = mode?["EigenValue"] as double?;
                        var derived = Compare("Modal", $"mode {i+1}", null, "Derived eigenvalue", "1/s^2", expected, actual, 0, 2);
                        double low = Lambda(periods[i]+.00005), high = Lambda(periods[i]-.00005);
                        checks.Add(derived with { AbsoluteTolerance = Math.Max(expected-low, high-expected),
                            Outcome = derived.Actual == null ? "unverified" : actual >= low && actual <= high ? "provisional" : "mismatched" });
                    }
                    checks.Add(Compare("SPEC2","1",0,"M3","kip-in",11730,Read("SPEC2","1","M3",0),0,3));
                    rows = Rows("JointDispl");
                    foreach (var (point, displacement) in new[] { ("3",.955), ("5",1.716), ("7",2.139) })
                        checks.Add(Compare("SPEC2",point,null,"U2","in",displacement,Read("SPEC2",point,"U2"),3,3));
                }
                else if (supplemental)
                {
                    checks.Add(Compare("1","1",null,"F3","kip",6.293,Read("1","1","F3"),3,3));
                    checks.Add(Compare("1","1",null,"M2","kip-in",-906.250,Read("1","1","M2"),3,3));
                }
                else if (product.IsEtabs)
                {
                    var beam = Engineering.Names(c, "FrameObj.GetNameList").Single(i =>
                        (string?)c.Checked("FrameObj.GetLabelFromName", new object[] { i }).Outputs["Label"] == "B1");
                    void Beam(string load, string component, double[] expected)
                    {
                        for (int i = 0; i < expected.Length; i++)
                            checks.Add(Compare(load, beam, 54*i, component, component == "V2" ? "kip" : "kip-in", expected[i],
                                Read(load, beam, component, 54*i), 2, load == "II" && (component == "V2" || i == 4) ? 3 : 2));
                    }
                    Beam("I","M3",[0,1687.50,3375,-337.50,-4050]);
                    Beam("I","V2",[-31.25,-31.25,68.75,68.75,68.75]);
                    Beam("II","M3",[0,2430,2430,0,-4860]);
                    Beam("II","V2",[-67.5,-22.5,22.5,67.5,112.5]);
                }
                else
                {
                    double[] expected = [-.02639,.06296,.06296,-.29630,.31250,.11556,.00651];
                    for (int i = 0; i < expected.Length; i++)
                    {
                        var joint = i < 4 ? "3" : "2";
                        var field = i < 4 ? "U3" : "U1";
                        checks.Add(Compare(cases[i], joint, null, field, "in", expected[i], Read(cases[i], joint, field), 5, 3));
                    }
                }
                return true;
            }
            finally { if (c.IsConnected) c.Disconnect(true); }
        });
        if (BridgeEvidence.Hash(source) != modelHash || BridgeEvidence.Hash(doc) != docHash)
            throw new Exception("Installed source changed");
        var report = new { schema_version = 1, product = product.Key, build, example, manual, revision = 0,
            model_sha256 = modelHash, document_sha256 = docHash, solver = "installed fixture settings", settings,
            document_product=product.IsEtabs?"ETABS":"SAP2000",document_revision=0,result_units="kip_in_F",
            fixture="Verification/Analysis Examples/"+Path.GetFileName(source),
            axes=product.IsEtabs ? "Local frame V2/M3, CSI joint U2" : "CSI joint axes",
            precision = "half last printed unit, no relative allowance", checks };
        BridgeJob.Atomic(Path.Combine(dir, "comparison.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        var lines = new List<string> { $"# {product.DisplayName} {build} - {example}", "",
            $"Source {report.document_product} {manual}, revision 0. Half a unit in the last published decimal place. Station in inches.", "",
            $"[Machine-readable evidence](comparison.json) includes solver settings and source hashes. Input units {settings["input_units"]}. Results use kip_in_F.", "",
            "| Page | Case | Object | Station | Field | Unit | Expected | Actual | Absolute error | Limit | Outcome |",
            "|---|---|---|---|---|---|---|---|---|---|---|" };
        lines.AddRange(checks.Select(x => FormattableString.Invariant($"| {x.Page} | {x.Case} | {x.Object} | {x.Station} | {x.Field} | {x.Units} | {x.Expected} | {x.Actual:G12} | {x.Error:G6} | {x.AbsoluteTolerance} | {x.Outcome} |")));
        BridgeJob.Atomic(Path.Combine(dir, "comparison.md"), string.Join(Environment.NewLine, lines));
        Console.WriteLine($"{dir} - {checks.Count(x => x.Outcome == "matched")}/{checks.Count} matched");
        if (checks.Any(x => x.Outcome is "unverified" or "mismatched")) Environment.ExitCode = 1;
    }
}
