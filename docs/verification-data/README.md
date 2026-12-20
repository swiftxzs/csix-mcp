# Development verification evidence

These results apply only to the listed examples and builds. No structural adequacy or bridge partition equivalence is established. The v2.4.4 package predates these changes.

## Published examples

| Product | Installed build | Example | Measured outcome |
| --- | --- | --- | --- |
| CSiBridge | 27.1.0.3731 | [1-001](csibridge/27.1.0.3731/Example%201-001/rev0/comparison.md) and [1-005a](csibridge/27.1.0.3731/Example%201-005a/rev0/comparison.md) | 7 displacements and 2 reactions matched |
| SAP2000 | 27.1.0.3560 | [1-001](sap2000/27.1.0.3560/Example%201-001/rev0/comparison.md) and [1-005a](sap2000/27.1.0.3560/Example%201-005a/rev0/comparison.md) | 7 displacements and 2 reactions matched |
| ETABS | 22.7.0.4095 | [01](etabs/22.7.0.4095/Example%2001/rev0/comparison.md) and [02](etabs/22.7.0.4095/Example%2002/rev0/comparison.md) | 20 member forces and moments, 3 periods and 4 response spectrum values matched. 3 derived eigenvalues provisional |

The absolute tolerance is half a unit at the printed decimal place. This is our rounding convention for published values. Relative tolerance is zero here. The derived eigenvalues use the period interval and cannot count as independent published checks. Missing or nonfinite measurements remain unverified. Each adjacent `comparison.json` records source hashes, page numbers, units, settings and full numerical differences.

From the repository root, build the regression runner. Run each product sequentially with its installed verification models and manuals. Use a new destination for candidate measurements and review differences before updating evidence. Rebuild after an approved evidence change to refresh the embedded reports.

```powershell
dotnet build RegressionTests -c Release -o dist/check
foreach ($product in 'csibridge','sap2000','etabs') {
    foreach ($suite in '--published','--published-extra') {
        & ./dist/check/RegressionTests.exe $suite $product dist/candidate
        if ($LASTEXITCODE) { throw "$product $suite requires review" }
    }
    & ./dist/check/csix.exe --product $product cli export_engineering_report
}
```

The exporter creates HTML, XLSX and PDF files in a unique folder under local application data, using the bundled product evidence only. It does not extract live design results. Use the JSON evidence for numeric processing. The workbook preserves the displayed strings.

## Validation status

The development build passed the offline regression suite, restricted profile checks and MCP handshakes with 99 CSiBridge, 82 SAP2000 and 83 ETABS tools. All three installed products passed the live inspection and analysis runs in hidden desktop COM sessions. The analysis fixture cross-checks signed frame force and joint displacement against native rows. The SAP2000 generation fixture verified nine truss members. The exported HTML, workbook and PDF text agreed for each product. Native plugin, visible multi-session selection, and product-specific table coverage have separate acceptance gates.

## Live workflows

1. Start a separate disposable product session. Use `get_model_profile` to check units, object counts and the analysis revision. Inspect geometry with `inspect_model_region`, `measure_distance` and `group_by_elevation`. Frame quantities use gross section area, chord length and material unit weight. They exclude openings, offset corrections, and area and solid quantities. Coincident frames are counted separately.
2. On a saved fixture run `run_analysis` with explicit execution confirmation. Inspect solver messages, then request `get_critical_results` or `get_force_envelope` with explicit cases or combinations. Preserve native local axes, steps and concurrent components. Cross-check the product-specific tables under the same display selection.
3. Use `compare_models` and `compare_analysis_results` with supplied rows, explicit keys and one-to-one mappings. Provide static load resultants including self-weight and distributed loads for `check_equilibrium`. These checks remain provisional. The gateway cannot prove a supplied inventory is complete.
4. For published examples run the suites above. Export the bundled report only after checking that the build and example revision correspond to the intended baseline.

| Product | Additional workflow | Limit |
| --- | --- | --- |
| CSiBridge | Inspect native request status, demands and design tables. Run `--batch-restart csibridge` to exercise recovery. | Single bridge and full length only. No combined envelopes, additional code claims or staged steel batching. |
| SAP2000 | Preview a planar frame or truss in an empty model with a defined section. Review the plan before passing its digest to `generate_structure`. | Generation is non-atomic. Review end releases, bracing, loads and supports independently. |
| ETABS | Inspect story forces, drifts, stiffness, diaphragms and mass participation. | Native values only. No irregularity verdict or automatic code selection. |

Run `--inspection <product>` on the regression runner to exercise a disposable three-unit frame. The inspection tools distinguish inferred elevations from assigned stories. Selection changes require a matching desktop COM session and affect only named frames. The API inventories expose view refresh but do not establish viewport capture, zoom or restoration support.

## Bridge comparisons

Use an inactive verified job with retained source files. The following commands use separate scratch copies. The small reference command reduces the demand inventory, reruns analysis and compares two partitions with an uninterrupted design of that same reduced input.

```powershell
& ./dist/check/RegressionTests.exe --small-reference $jobId 1 false
& ./dist/check/RegressionTests.exe --bridge-reference $jobId 900
& ./dist/check/RegressionTests.exe --compare-bridge $jobId $referenceFolder dist/diagnostics
```

A diagnostic comparison requires matching source evidence, table coverage and result hashes. The JSON and CSV report exact displayed controls, sign, ties, associated values and source row numbers. No published precision has been established for bridge equivalence. Even exact agreement remains provisional. No combined report is emitted.

### Small-fixture matrix

All three runs used CSiBridge 27.1.0.3731, AASHTO LRFD 2020 and kN_m_C. Each reduced fixture has three requests, eight station sides and two partitions, with one demand set per request per partition. The JSON links preserve actual assignments, source fingerprints, result hashes and field-level outcomes.

| Family | Reference time | Same displayed control and identity | Same value with additional ties | Max absolute displayed delta |
| --- | ---: | ---: | ---: | ---: |
| [Reinforced box](bridge-box.json) | 56.2 s | 318 | 162 | 0 |
| [Tee](bridge-tee.json) | 48.4 s | 333 | 147 | 0 |
| [Precast I](bridge-precast.json) | 36.2 s | 856 | 8 | 0 |

All 1,824 primary displayed values were equal. In 317 field comparisons the split results included the original control and additional equal-value controllers. These observations remain provisional. The comparisons use maximum and minimum flexure demand with associated resistance, maximum and minimum stress, and the largest flagged shear demand/capacity ratio with associated forces and resistance. Neither the governing rules nor unrounded values have been independently verified.

The full box reference exited after 223.8 seconds without updating the design file. The full tee run did not produce a completed reference. Full precast, larger partition sizes, reversed order and alternate unit systems remain unverified. These cases cannot inherit the reduced-fixture outcomes.

## Performance and workflows

`benchmark_tools` measures one enabled inspection operation, including UTF-8 serialization, for 1 to 10 runs. Unsorted, unfiltered CSV export projects rows lazily from the native arrays. Sorting and filtering can still materialize the table. External changes cannot always be detected, so live results are not cached.

`list_bake_suggestions` previews identical successful read-only batches observed at least twice in this server session. `accept_bake_suggestion` requires the reviewed steps, a new name and explicit review. It does not replay the batch. Suggestions exclude confirmations and are discarded on exit.


### Reproducing the memory measurement

Run each mode in a new Release process on Windows x64. The input contains 200,000 rows of eight boxed doubles, allocated before timing. The measured operation projects the rows and sums every value. The peak working set includes the input and runtime. CSI transfer, CSV formatting and file I/O are excluded. These single runs are observations, not release thresholds.

```powershell
& ./dist/check/RegressionTests.exe --benchmark-projection stream 200000
& ./dist/check/RegressionTests.exe --benchmark-projection materialize 200000
```

| Mode | Elapsed ms | Peak working set in bytes | Sum |
| --- | ---: | ---: | ---: |
| Stream | 184.04 | 104747008 | 1279999200000 |
| Materialize | 415.30 | 187047936 | 1279999200000 |

## Input conventions

For `check_equilibrium`, give the case, `case_type` of `linear_static`, CSI units, global origin, nonnegative force and moment tolerances, and all five inventory arrays named `concentrated`, `distributed`, `self_weight`, `other` and `reactions`. Give each entry a unique ID in `id`, matching case and units, a global position in `at`, and vectors in `force` and `moment`. For `axes` of `local`, include a right-handed orthonormal `basis` with the three local unit vectors expressed in global coordinates. Otherwise use `global`. For straight distributed or self-weight loads, replace the force and moment with a global `end` and force-per-length vectors `q_start` and `q_end`. Intensity varies linearly. Avoid counting the same load twice.

For revision tools supply `before` and `after` objects with `revision`, `units`, `axes` and `rows`. Include `object` in `keys` and add `case` for analysis comparisons. Include station, side and step as appropriate. Provide old-to-new names in `object_map` and `case_map`. Compare one quantity at a time when using a nonzero absolute tolerance.

## Migration from v2.4.4

Rebuild the gateway and restart the MCP client to refresh discovery. Existing synchronous batches remain available. For background design run analysis, save in place and call `start_bridge_design_job`. Use the returned ID with `get_bridge_design_job`. Confirm execution explicitly when starting, cancelling or resuming. A cancellation request requires subsequent confirmation of the terminal state. A resume creates a new job ID. Manifests without retained result hashes, unresolved processes, a changed source inventory, or a different partition plan cannot supply reusable batches. Keep older evidence for inspection and start a fresh job when it cannot be reused.

On the box fixture, cancellation during batch 2 left batch 1 verified. A second observer process read the replacement manifest. The replacement reused batch 1, ran batches 2 through 5 and verified all five in 223 seconds. The source BDB stayed byte-identical. This tests observer reconnection while the source gateway remains available. Crash recovery from an unknown native state is still blocked.
