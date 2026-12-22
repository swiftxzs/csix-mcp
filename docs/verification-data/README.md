# v2.5.0 verification evidence

These results apply only to the listed examples and builds. No structural adequacy or bridge partition equivalence is established. The v2.4.4 package predates these changes.

## Results at a glance

- 45 published observations matched. Three eigenvalues derived from printed periods are provisional.
- Nine completed diagnostic runs compared 5,856 observations, including replays of the same inputs. The primary displayed values agreed. Of those observations, 4,698 also had identical controllers, 1,146 had additional ties and 12 had different controllers.
- Across 3,000 display-unit checks, 2,110 normalized displayed values differed. See the field-level deltas below.
- The full box file remained unchanged. The reduced size-4 tee and full precast I references timed out. These attempts contribute no numerical observations. Do not treat any of these comparisons as a combined bridge design report.

## v3.0.0 additions

The [scope folder](scope) holds comparisons for station ranges, a model with two bridges and AASHTO LRFD 2017. Each JSON file records the SHA-256 of its CSV. [Benchmark results](benchmark-v3.json) cover table and result reads. See the [results and limits](../verification.md#v300-bridge-scope).

## Published examples

The [installed inventory](inventory.json) lists 282 CSiBridge, 281 SAP2000 and 36 ETABS models, along with 189 installed manual files across the three products. Six example models were executed. The [reference index](reference-index.json) pins the model and document fingerprints, expected values, units, locations, tolerances and page numbers independently of measured values. The two CSiBridge examples use the SAP2000 verification documents supplied with CSiBridge. All six documents identify revision 0.

The baseline uses `kip_in_F`. Static displacements have an absolute tolerance of 0.000005 in. Reaction tolerances are 0.0005 kip or kip-in. ETABS beam tolerances are 0.005 kip or kip-in. Period tolerance is 0.00005 s. The spectrum displacement and moment tolerances are 0.0005 in and 0.5 kip-in respectively. The mode key is the Modal case and one-based step number. Example 02 records the native modal and directional combination codes, damping, function, scale and rotation in [its evidence](etabs/22.7.0.4095/Example%2002/rev0/comparison.json).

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

To refresh the installed inventory separately, run `./dist/check/RegressionTests.exe --verification-inventory dist/candidate`. Compare both the model and the manual with the pinned hashes before accepting new results. A different build requires its own baseline. Keep missing builds unverified.

The exporter creates HTML, XLSX, PDF and JSON files in a unique folder under local application data, using the bundled product evidence only. It does not extract live design results. Use the JSON evidence for numeric processing. The workbook preserves the displayed strings.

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

### Reordered demand checks

The original and reversed planner runs used identical saved input hashes and the same uninterrupted reference within each pair. The verifier compares each key, displayed value, diagnostic category, demand set, controlling combination and associated quantities. It ignores the ordering of tied records and partition row numbers. No observation changed across the three pairs.

| Family | Original observations | Reordered observations | Changed observations |
| --- | --- | --- | ---: |
| Box | [480 rows](bridge-box.csv) | [480 rows](bridge-box-reverse.csv) | 0 |
| Tee | [480 rows](bridge-tee.csv) | [480 rows](bridge-tee-reverse.csv) | 0 |
| Precast I | [864 rows](bridge-precast.csv) | [864 rows](bridge-precast-reverse.csv) | 0 |

### Additional partition sizes

| Fixture and plan | Assignments | Referenced cases | Combinations | Standalone time | Numerical comparison |
| --- | ---: | ---: | ---: | ---: | --- |
| [Box size 2](bridge-box-s2.json) | 9 | 8 | 36 | 116.3 s | [480 equal displayed values](bridge-box-s2.csv), including 150 additional ties and 12 different controls |
| [Tee size 4](bridge-tee-s4.json) | 14 | 7 | 65 | 360.3 s | Unverified, standalone timeout |
| [Precast I size 4](bridge-precast-s4.json) | 26 | 10 | 17 | 53.1 s | [864 equal displayed values](bridge-precast-s4.csv), including 354 additional ties |
| [Precast I size 8](bridge-precast-s8.json) | 26 | 10 | 17 | 53.1 s | [864 equal displayed values](bridge-precast-s8.csv), including 8 additional ties |

The two larger precast runs used the same uninterrupted reference and identical saved input. Size 4 produced three partitions and size 8 produced two. Despite equal displayed values, the number of additional tied controls changed from 354 to 8. Both outcomes remain provisional.

In the size-2 box fixture, 12 minimum-flexure comparisons identified a different controlling combination. For example, at station 6 m, before the cut, the left exterior girder had a displayed minimum demand of 2483.3556 kN-m and negative resistance of zero. The reference returned DSet-3 and Str-III6. The two batches returned DSet-1 with Str-I6 and DSet-2 with Str-II6. Numerical identity cannot establish that the same assignment governs. Keep both traces and review the native results. No utilization ratio is inferred from zero resistance.

### Display-unit round trips

For each family the test opens a disposable copy of the verified first batch, switches the force unit from kN to N, reads the same station, face, part and controller, and converts the displayed numbers back to kN and m. It checks the restored display units before disconnecting. The results remain provisional because no field-specific tolerance was published. These are comparisons of displayed values, not fresh analyses.

| Fixture | Values read | Different after conversion | Maximum stress difference (kN/m^2) | Maximum force difference (kN) | Maximum moment difference (kN-m) |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Box](units-box.json) | 912 | 560 | 0.00491 | 0.00048 | 0.00005 |
| [Tee](units-tee.json) | 912 | 584 | 0.00498 | 0.00047 | 0.00005 |
| [Precast I](units-precast.json) | 1,176 | 966 | 0.005 | 0.00047 | 0.00005 |

All displayed shear ratios stayed identical. The observed differences are consistent with display rounding. They do not establish an allowable tolerance. See the [slow-run record](slow-bridge-runs.md) for unverified configurations and reproduction details.

### Reproduce the comparison matrix

The commands below use an inactive job from `--batch-box csibridge` with all source sidecars retained. Substitute `tee` or `precast` with the corresponding source job. Use a new destination for each run. Jobs are sequential and may take several minutes. The harness keeps native copies outside the repository.

```powershell
& ./dist/check/RegressionTests.exe --bridge-suite box $jobId dist/candidate/box
& ./dist/check/RegressionTests.exe --repartition $referenceFolder 1 true dist/candidate/reordered
& ./dist/check/RegressionTests.exe --bridge-units $smallJobId dist/candidate/units
& ./dist/check/RegressionTests.exe --verify-matrix docs/verification-data
```

`--bridge-suite` uses a two-set fixture per family at size 1 and then a larger fixture at size 2 for box, 4 for tee or 8 for precast. It also reuses the larger precast reference at size 4. This covers the production defaults and each supported partition size across the suite. A size means the maximum assignments per request in a partition. Round-robin distribution may yield fewer. Each fixture is compared with its own uninterrupted output. Do not compare different fixtures to infer an effect of size alone. Size 8 cannot split the supplied box or tee examples because their largest requests have five sets.

`--repartition` copies the previously saved source and reverses the planner input without reanalyzing or resaving. Reference and partitioned results must have matching source hashes, build, code, units, demands, combinations and station sides. The planner order test does not change the order of records inside the native BDB. Synthetic tests cover repeated service assignments, nested dependencies, zero resistance, decimal commas and near ties. The live comparisons retain all exact ties after deduplicating the same assignment, combo, step and associated values.

The observation CSV files record the primary displayed values, signed difference (partitioned minus uninterrupted), diagnostic status and controllers. `b0:r5` means row 5 of the uninterrupted table. Positive batch numbers refer to one-based partition numbers. The model uses kN and m. Flexure demand and resistance and Mu are in kN-m, Vu, Nu and Vr in kN, stress in kN/m^2 and DCRatio dimensionless. Zero absolute and relative allowances here describe exact comparison of the displayed numbers. They do not define an engineering tolerance. `unverified` remains the equivalence outcome even when the diagnostic status is `provisional_equal`.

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

## v2.5.1 independent control audit

The original v2.5.1 audit covered nine reduced comparisons. The [current audit summary](control-audit.json) also includes the v2.6.3 rerun. A separate Python implementation read the retained CSI table exports and checked their SHA-256 hashes against the matrix. It compared 12,576 per-batch source traces in each export format, including row number, location, controlling assignment, step, tie count and concurrent values. The replay uses decimal arithmetic on the displayed strings, including decimal commas and exponents. It selects signed minima and maxima and uses the native shear controller flag. It does not recalculate CSI design equations.

All 5,856 displayed primary values agreed with the uninterrupted runs. Of these, 4,698 had identical control sets, 1,146 included additional ties and 12 had different controls in the size-2 box comparison. The replay compares the set, combination, step and concurrent fields together. Zero resistance remains a reported value. No ratio is inferred from it.

The existing alternate-unit summaries record 2,110 differences in 3,000 normalized observations. These counts come from the unit evidence files. The replay did not rerun CSI. No published bridge equivalence precision was established for these fixtures. Exact displayed matches remain provisional. The [three unavailable references](slow-bridge-runs.md) are excluded. Combined reporting remains disabled.

To reproduce on the original Windows validation host, use Python 3.11 or newer and a Release build. The script reads retained jobs in `%LOCALAPPDATA%\csix\bridge-jobs` and searches `%TEMP%\csix-uninterrupted-*` for reference exports by hash. Pass `--references DIR` to change the parent directory. The gateway creates fresh diagnostic directories in the jobs. The script writes the summary to stdout only after all comparisons pass.

```powershell
python RegressionTests/audit_controls.py CSiBridge.Mcp/bin/Release/net10.0-windows/csix.exe --pages
```

The offline `--verify-matrix docs/verification-data` check compares the committed audit to the recorded native hashes, comparison outcomes and unit counts. It requires no private models.

## v2.6.3 box partition review

The [size 2 run](bridge-box-s2.json) and [size 1 rerun](bridge-box-s2-split.json) share the saved model, analysis hashes, nine demand assignments and uninterrupted reference. CSiBridge 27.1.0.3731 ran three new partitions on temporary copies. The size 1 rerun assigned one demand set per request per partition.

| Displayed result versus uninterrupted reference | [Size 2](bridge-box-s2.csv) | [Size 1](bridge-box-s2-split.csv) |
| --- | ---: | ---: |
| Matching controls | 318 | 318 |
| Reference controls plus additional ties | 150 | 162 |
| Different controls at the same displayed value | 12 | 0 |

All 12 changes involved DemandMin on the Before side of stations 6, 12 and 18 across four girders. In the size 2 output, DSet-1 and DSet-2 controlled at the displayed value. With separate batches, DSet-3 / Str-III6 also appeared, matching the uninterrupted controller. At station 6 the displayed minimum was 2483.3556 kN-m and ResistNeg was zero. No ratio was calculated. Displayed equality cannot distinguish hidden precision from internal tie selection.

The ten reduced comparisons now total 6,336 observations and 14,016 per-batch traces. Of these observations, 5,016 matched controls, 1,308 included additional ties and 12 retained a controller difference. The three unavailable references and alternate-unit differences remain unresolved. Combined reporting stays disabled.

On the original validation host, rerun `RegressionTests.exe --repartition <reference-directory> 1 false <new-output-directory>` against the retained size 2 reference. The independent replay command above also checks paginated results. The offline matrix check verifies the paired CSV classifications, source hashes and recovery of the reference controller in all twelve ties.
