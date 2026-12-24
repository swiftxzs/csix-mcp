# Build and verify csix-mcp

[Back to the README](../README.md) · [Client setup](setup.md)

Use the .NET 10 SDK on Windows x64. The gateway and headless regression checks can run without a CSI installation. The regression suite uses a fake model, isolated discovery files and local test pipes to check product selection, legacy CSiBridge compatibility and response handling.

```powershell
git clone https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp.git
cd csix-mcp

dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release
dotnet run --project RegressionTests -c Release

# Verify any installed CSI product (headless MCP handshake + COM reflection + CHM index)
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product csibridge --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product sap2000   --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product etabs     --selftest
```

## v3.0.0 Cross-product review

Run each suite with a licensed product. They use disposable models in instances they start. `--capture` opens a visible window.

```powershell
foreach ($product in 'csibridge','sap2000','etabs') {
    foreach ($suite in '--review','--capture') {
        dotnet run --project RegressionTests -c Release -- $suite $product
        if ($LASTEXITCODE) { throw "$product $suite failed" }
    }
    dotnet run --project RegressionTests -c Release -- --tables $product 1000 20
    if ($LASTEXITCODE) { throw "$product tables failed" }
}
```

| Check on 2026-12-22 | SAP2000 27.1.0.3560 | CSiBridge 27.1.0.3731 | ETABS 22.7.0.4095 |
| --- | --- | --- | --- |
| `review_model` | Passed | Passed | Passed |
| Table export identical to the array API | Passed | Passed | Passed |
| Cached rows equal uncached rows | Passed | Passed | Passed |
| No reuse after outside unit, load or analysis changes | Passed | Passed | Passed |
| `capture_model_view` | Passed | Passed | Unsupported, model views came back empty |

The review fixtures are small static models. They check the workflow and its outcomes, not engineering adequacy.

### Benchmarks

Median time for 1,000 frames and 3,000 result rows, over 20 runs. Products ran one after another on one machine. The [raw summary](verification-data/benchmark-v3.json) has p95, failures and allocations.

| Read | SAP2000 | CSiBridge | ETABS |
| --- | ---: | ---: | ---: |
| Frame forces, uncached | 26 ms | 34 ms | 64 ms |
| Frame forces, cached | 2 ms | 5 ms | 5 ms |
| Table export, streamed | 192 ms | 193 ms | 1,166 ms |
| Table export, array API | 171 ms | 198 ms | 792 ms |
| Joint coordinates, one table | 115 ms | 118 ms | 952 ms |
| Joint coordinates, one call per joint (5 runs) | 153 ms | 449 ms | 507 ms |

- Streaming does not save time and was slower in ETABS. It allocated 36 to 42 percent less memory in the gateway.
- A bulk table is not always faster than individual calls. ETABS was faster with individual calls here.

These figures come from one session and are not release thresholds.

## v3.0.0 Bridge scope

Each run designs a 24 m concrete tee in two batches and compares every displayed value with one uninterrupted CSiBridge design. The requests cover part of the span, including one-sided and multiple ranges. Run them one at a time.

```powershell
foreach ($scope in 'range','multi','code:AASHTO LRFD 2017') {
    dotnet run --project RegressionTests -c Release -- --bridge-scope $scope "dist/scope/$($scope.Split(':')[0])"
    if ($LASTEXITCODE) { throw "$scope failed" }
}
```

| Configuration | Values compared | Same value and controls | Same value, additional ties | Different values |
| --- | ---: | ---: | ---: | ---: |
| [Station ranges](verification-data/scope/bridge-tee-range.json), LRFD 2020 | 264 | 181 | 83 | 0 |
| [Two bridges in one model](verification-data/scope/bridge-tee-two-bridges.json), LRFD 2020 | 264 | 175 | 89 | 0 |
| [Station ranges](verification-data/scope/bridge-tee-lrfd2017.json), LRFD 2017 | 264 | 181 | 83 | 0 |

**Limits**

- The comparisons are provisional and combined reports stay disabled. Box and precast sections were not compared with these scopes.
- LRFD 2017 and 2020 gave the same values for this fixture apart from stresses near zero. The run does not show that codes with different rules work.
- Only one bridge was designed in the two-bridge run. The second bridge had placeholder requests, which the batches removed from their scratch copies.
- LRFD 2024 is rejected before launch. This CSiBridge build exposes no numerical result tables for it.
- CAN/CSA-S6-19 produced no superstructure requests with CSI's default generator, so there was nothing to batch.
- Other codes return a warning that no reference comparison covers them. Steel sections remain unsupported.

`generate_default_bridge_loads` warns when CSI moves existing requests to the named bridge. In the two-bridge fixture, generating for the second bridge took all three requests from the first.

## v2.7.0 Inspection and reports

Run the suites separately on Windows with licensed products. They launch hidden desktop COM instances and create disposable models.

```powershell
foreach ($product in 'csibridge','sap2000','etabs') {
    dotnet run --project RegressionTests -c Release -- --inspection $product
    if ($LASTEXITCODE) { throw "$product inspection failed" }
}
dotnet run --project RegressionTests -c Release -- --stories etabs
```

**Frame inspection.** The 3 m frame has a 0.3 by 0.2 m rectangle and a unit weight of 77 kN/m3. The expected gross volume is 0.18 m3 and weight is 13.86 kN. End offsets of 0.1 and 0.2 m remain in the returned metadata. The fixture requests XY, XZ and YZ projections, verifies selection readback and rejects a different session ID. A zero unit weight leaves the estimate missing. ETABS accepts an explicit opening. The tested SAP2000 and CSiBridge builds reject that setter, so their fixtures use an ordinary area and check for an unknown opening flag.

**ETABS 22.7.** A two-story cantilever has floors at 3 and 6 m with a named diaphragm on each. Loads of 10 and 5 kN along X give bottom shear magnitudes of 15 and 5 kN and moment magnitudes of 60 and 15 kN m on the respective stories. The test checks case, drift direction, diaphragm IDs, floor elevations and the presence of modal rows. Stiffness was unavailable and rigidity coordinates were blank. No irregularity thresholds were evaluated. Populated stiffness, shell diaphragm assignments and pier and spandrel design summaries require separate live comparisons.

**Reports.** The offline regression suite checks all six bundled comparison examples. It reads every JSON row back against the HTML table, Excel worksheet and PDF text. This is a consistency check across formats, independent of live model analysis.

**Limits.** The installed cView interfaces expose refresh methods only. The SVG uses global joint coordinates. Native viewport capture, zoom, visible multi-session operation, plugin selection and general geometric overlap deductions remain outside this coverage.

## v2.6.4 SAP2000 diagnostics

Run each suite separately with a licensed SAP2000 installation. Each creates a temporary model in a fresh instance.

```powershell
foreach ($suite in '--generate','--generate-frame','--sap-members','--sap-results') {
    dotnet run --project RegressionTests -c Release -- $suite sap2000
    if ($LASTEXITCODE) { throw "$suite failed" }
}
```

SAP2000 27.1 checks covered a nine-member truss and a five-member frame, section and release readback, cable geometry, a tension-only assignment, zero hinge assignments and missing design results.

The 3 m cantilever produced two buckling factors matching the displayed native table, six nonlinear static steps ending at global reactions of -10 and +20 kN in X and Z, and 31 direct integration samples at 0.01 s intervals. Signed U1 extrema, their times and concurrent U3 values matched the displacement rows. The test checks output option restoration. The steel summary for STRENGTH agreed with the native ratio of 0.25719 to displayed precision.

These comparisons test data extraction. They do not establish design adequacy. Populated concrete design summaries, yielded hinge states, modal and nonlinear histories, and an actual nonconverged case still need live comparisons.

## v2.6.3 request diagnostics and batch envelopes

The development build opened temporary copies of the first solved batch from each retained v2.6.0 box, tee and precast test job in separate CSiBridge sessions. Both status and diagnostics returned three requests and eight visible station rows per request for each model. The tests checked that diagnostics reported demand assignments and that retained source files stayed unchanged.

To repeat on a supported complete local job with retained model files, set `$env:CSIX_TEST_JOB` to its ID, then run `dotnet run --project RegressionTests -c Release -- --job-status csibridge`. The fixture expects the three requests and eight station sides used in these examples.

The [paired box test](verification-data/README.md#v263-box-partition-review) used a fresh design run on disposable copies. An independent decimal replay matched 14,016 traces across the paginated envelope, JSON and CSV interfaces. This checks extraction against native rows. Combined equivalence remains unverified.

## v2.6.2 load audits

The Release build tested three temporary 24 m models in CSiBridge 27.1.0 through out-of-process COM. Each generated moving case resolved one assignment to two floating lanes and a nonempty vehicle class. The precast model returned 16 tendons and 16 force or stress assignments. Box and tee models contained no tendon objects and correctly returned incomplete prestress coverage.

Run `dotnet run --project RegressionTests -c Release -- --loads-pc csibridge` and repeat with `--loads-box` and `--loads-tee`. The tests check generated inputs before analysis. The precast display table for tendon force or stress returned an error during investigation, so the validator reads the native tendon object API. Offline negative fixtures cover broken lane, vehicle and class references, invalid scales, missing factors, coincident geometry, unknown patterns, missing jacking metadata and unavailable or negative loss inputs.

## v2.6.1 staged construction

The local Release build passed four temporary 24 m fixtures on CSiBridge 27.1.0 through out-of-process COM. Each test started a new application, generated default loads and called the [read-only validator](tools.md#validate-staged-construction) before analysis.

| Test argument | Fixture | Stages | Operations | Expected result observed |
| --- | --- | ---: | ---: | --- |
| `--stage-i` | Steel I | 5 | 17 | Two staged cases each for Mdnc and Mdc |
| `--stage-u` | Steel U | 5 | 15 | Two staged cases each for Mdnc and Mdc |
| `--stage-pc` | Precast I | 4 | 12 | Supported checks passed |
| `--stage-missing` | Steel I without generated staged cases | 0 | 0 | Missing Mdnc and Mdc flagged |

Reproduce with `dotnet run --project RegressionTests -c Release -- --stage-i csibridge`, substituting each argument above. Counts apply to these fixtures. Offline tests cover synthetic multi-stage transitions, inherited and cyclic dependencies, invalid loads, overlapping groups, inactive members and blank CSI placeholder rows. No steel batching or numerical design equivalence is claimed.

## v2.6.0 bridge recovery

On 2026-12-20, the Release build ran disposable 24 m models in CSiBridge 27.1.0.3731 through out-of-process COM with AASHTO LRFD 2020 and kN_m_C units. Each source BDB remained byte-identical through design. The harness checked 24 status rows per batch. Independent checks compared the output BDB and JSON hashes with the summary, verified the source snapshot and matched the exported assignments to the approved demands.

| Family | Batches | Unique assignments | Status rows | Native seconds | Job seconds | Job folder MiB | Peak CSI working set GiB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Precast I | 6 | 104 | 144 | 269.0 | 408.0 | 67.3 | 2.00 |
| Concrete box | 5 | 14 | 120 | 160.1 | 269.3 | 14.1 | 1.75 |
| Concrete tee | 5 | 14 | 120 | 162.1 | 279.0 | 13.6 | 1.65 |

Job time includes preparation and read-back. Peak memory sums local CSiBridge working sets sampled every two seconds and can double-count shared pages. License use was not metered. Sequential design still requires an available CSI license for additional processes. The shorter service group in box and tee repeats its first demand in the final batch. Each repeated assignment counts once.

All three foreground runs finished without a warning under the 1,800-second gateway and 300-second native limits. A separate one-second native limit stopped a box design and recorded incomplete coverage. These runs preceded the status-reader contention fix. Coverage does not establish structural adequacy or equivalence to uninterrupted design.

The final recovery test cancelled a temporary box job during batch 2. After closing both the gateway and CSiBridge, the harness reopened the unchanged source in a new session. The replacement job copied batch 1 with identical BDB and result JSON bytes, ran batches 2 through 5 and verified all 14 unique assignments and 120 status rows. The packaged diagnostics exporter also confirmed coverage on all three foreground jobs.

A 60-second foreground test logged one warning, timed out during native design and returned the job ID with incomplete coverage. For long jobs, prefer `start_bridge_design_job` and poll `get_bridge_design_job`. A cancellation request is asynchronous. Wait for `active=false` and a known terminal state. Never restart an uncertain worker automatically.

### Preserve a job across a restart

If the source remains open, leave it unchanged. If you need to close a gateway-started CSiBridge instance before resuming, the usual close checkpoint can rewrite the BDB. Use the following procedure only when all intended edits have already been saved. **Any unsaved edits will be discarded by this close operation.**

1. Confirm that the job is inactive and failed or cancelled. Record the original ID, source path and bridge name. Keep its scratch files.
2. Call `disconnect` with `close_app=true`, `preserve_job_id` set to the original ID, `confirm_model` set to the exact active path and `confirm_destructive=true`. This checks the locked source file and associated analysis hashes and checkpoints the on-disk model without another save.
3. Start a fresh gateway and CSiBridge session. Reopen the same saved model and call `resume_bridge_design_job` with `name`, `job_id` and `confirm_execution=true`. A changed source, build, analysis inventory or partition plan requires a fresh design.
4. Poll the new ID until inactive. Inspect `reused_from` on the retained batches and confirm `coverage_verified=true`. The original manifest and output files are preserved. Cleanup is blocked while verified files are being copied.

Run these checks individually from the repository root with a local CSI installation. Each command starts a new application and creates a temporary model. The job evidence remains under `%LOCALAPPDATA%\csix\bridge-jobs`.

```powershell
foreach ($case in 'precast','box','tee','interrupt','restart','gateway') {
    dotnet run --project RegressionTests -c Release -- "--batch-$case" csibridge
    if ($LASTEXITCODE) { throw "Bridge check failed for $case" }
}
```

## v2.5.0 verification

The [release evidence](verification-data/README.md) includes the installed example inventory, solver configuration, published targets and diagnostic bridge comparisons. Run the offline check from the repository root after building.

```powershell
dotnet run --project RegressionTests -c Release -- --verify-matrix docs/verification-data
```

The check verifies the fixed targets and source hashes independently of measured outputs. It also reconciles per-row bridge observations with their field totals. A successful check means the evidence is internally consistent. It cannot establish bridge equivalence.

## Release verification

Compare the ZIP against the accompanying SHA-256 file. After the release verification workflow succeeds, use GitHub CLI to check its signed statement.

```powershell
gh attestation verify csix-v2.4.4-win-x64.zip --repo swiftxzs/etabs-sap2000-csibridge-mcp --predicate-type https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/release-verification/v1
```

The statement covers the archive digest, ZIP integrity, the four DLL versions and commit, and installer and plugin registration checks in isolated profiles. The [audit](guide-audit.md) lists the remaining limits.

## Live checks for this release

The v2.4.0 inspection fixture created a frame, a triangular area and an isolated joint. All three products returned the expected two components and one isolated joint. The static fixture included a 20 kN compressive load on a 3 m member. The benchmark checks member axial force against −20 kN and vertical displacement against −60/(EA) metres using the model’s section area and elastic modulus. The displacement tolerance is 0.01% and the member force tolerance is 0.00001 kN.

The v2.4.0 checks used fresh application instances and temporary models. All three products passed save and reopen, preflight, snapshot comparison, static analysis, load modification and reanalysis. For a 3 m cantilever, a 10 kN lateral force gave base FX of -10 kN and MY of -30 kN·m. At 25 kN the expected reactions were -25 kN and -75 kN·m. All four comparisons passed with an absolute tolerance of 0.00001 in the respective units.

| Application | Additional checks passed |
| --- | --- |
| CSiBridge 27.1.0 | P-Delta, eigenmodes, response spectrum, moving load, steel I and U design, plugin via test host |
| SAP2000 27.1.0 | P-Delta, eigenmodes, response spectrum |
| ETABS 22.7.0 | P-Delta, eigenmodes, response spectrum |

On the 24 m staged steel I bridge, all ten analysis cases finished. With two deck segments the model had eight cuts. Cut 4 returned a MOVE1 M3 envelope of 0 to 5446.31 kN·m.

**Reopening an ETABS model.** In a new ETABS 22 process, a 25 kN load on the reopened test model produced -1905 kN·m instead of -75 kN·m even though the display units were correct. The gateway now initializes a blank model in the selected units before a confirmed open in a gateway-started, unsaved ETABS session. Attached sessions are excluded. The repeat test verified the 3 m height before changing the load and obtained -75 kN·m. Check a known dimension and reference reaction on your own models.

### Batched superstructure design

Use `run_bridge_design_batches` from a connected **CSiBridge** session with the `full` or `analysis` profile. This execution tool requires risk level 3 or higher. It launches additional CSI processes that need a license and local disk space. Use [long-run setup](setup.md#long-running-csibridge-designs) or set `--tool-timeout-sec 1800` and allow the client more time. The per-design deadline defaults to 300 seconds and accepts 1–3600. The gateway deadline covers the entire operation including setup and read-back.

1. Update the bridge, save the BDB, call `run_analysis` and then `save_model` in place in the same gateway session. Version 2.4.3 and later require this sequence even for a reopened solved model. Keep the matching analysis files beside it. Leave the model unchanged while the tool runs.
2. Run `validate_bridge_design` and review the target, units and assignments. Use one bridge, exactly three enabled concrete box, tee or precast I requests (flexure, shear and service stress), combination-based demands, and both sides from bridge start to end. For precast, generate the staged cases. The tested code is AASHTO LRFD 2020.
3. After approval, call the tool with the exact bridge object name. The following example uses MCP arguments.

```json
{"name":"BOBJ1","confirm_execution":true,"batch_timeout_sec":300}
```

The gateway records an in-memory inventory at the analyzed save. It hashes the BDB and recognized MSH, K_ and Y sidecars with SHA-256. A missing or empty BDB or Y_ prevents verification. A `batch_verification_warning` on save means the inventory could not be recorded. Repeat analysis and save after correcting the problem. The receipt is session-local and cannot establish the origin of files substituted before the save. Avoid external edits throughout the job.

Before design, the gateway compares the inventory before and after copying, verifies the copy, checks the analysis lock and required cases, then compares bridge, installed build, design code, units, request types, demand sets, station sides and combination members and factors. It checks prepared files before each launch and requires changed BDB content and timestamp after native design.

The gateway snapshots the saved BDB and analysis sidecars in a new per-user job folder. Unsaved edits are excluded. It distributes sets across copies, targeting one set per concrete request or up to eight per precast request. Where a request has fewer sets than batches, the first set repeats so the request stays active. A maximum of 64 batches is supported. It removes unrelated combinations only on those copies, checks nested members and factors, then runs CSiBridge `/B P /C` sequentially.

For foreground runs, v2.6.0 checks the remaining gateway time before each native launch. It warns once if the next native limit alone could consume the remaining time or if the mean duration of completed design and verification cycles predicts a deadline overrun. Setup consumes gateway time and is excluded from the average. The estimate cannot predict a stalled native process. Neither deadline changes.

Watch stderr or `progress.log` in the reported folder for the batch number, native PID, elapsed and CPU time. A native deadline stops the launched design process tree. A cancelled COM operation may still finish. Inspect the folder before retrying. Failed or incomplete runs must not be used as verified results.

**Export schema 2** - Read the `tables` field in `results.json` instead of the top-level table map used in v2.4.2. Each batch includes `schema_version` and `evidence` with its assignments and source information. The MCP response references the full on-disk summary via `evidence.summary_file`.

Coverage checks require finite flexure demand extrema and positive and negative resistance, shear Vu, Mu, Nu, Vr and DCRatio, and stress extrema. Decimal commas and scientific notation are accepted. A present shear Step column may be null for a single-valued combination. Stress coverage requires six named points per girder for box and tee, or six each on beam and slab for precast. Other point layouts remain unverified. Girder coverage compares observed names across requests and cuts. A girder absent from every table cannot be detected by this comparison alone. A successful coverage check can include native failure flags.

On success `summary.json` lists each batch, demand assignments, elapsed design time, result counts and model path. Each batch folder includes `design.bdb` and `results.json` with station status, flexure, shear and stress rows. Review the individual envelopes across **all** copies. No results are merged into the original BDB. Equivalence to one uninterrupted design has not been established. The copies contain model data and remain on disk for review. Archive what you need and remove them when finished.

Run the end-to-end tests with a local installation and license from the repository root. Each creates a fresh 24 m bridge and checks the saved source bytes after design.

```powershell
dotnet run --project RegressionTests -c Release -- --batch-box csibridge
dotnet run --project RegressionTests -c Release -- --batch-tee csibridge
dotnet run --project RegressionTests -c Release -- --batch-precast csibridge
```

### Bridge job recovery

In v2.4.4 the gateway creates `%LOCALAPPDATA%\csix\bridge-jobs\<job_id>\job.json` after validating the input plan and before copying files. Jobs from older versions have no manifest. Keep this directory private. It contains model copies, local paths and engineering results.

The minimum space check allows for the source snapshot, all batch copies and 64 MiB extra. Native outputs may require more. Check the CSI installation and license if startup fails. The gateway prepares copies together, then launches each native design and opens a separate CSI worker to verify its saved results before starting the next design.

1. Call `list_bridge_design_jobs` with no arguments from a CSiBridge full or analysis gateway. If the original gateway is busy, use a separate gateway under the same Windows user. These tools require no CSI connection.
2. Call `get_bridge_design_job` with the returned `job_id`. Inspect `active`, `phase`, `last_verified_batch`, native PID and exit code, and any failure. The compact response includes the full manifest path. The checksum detects accidental changes. A lost worker lease during an unfinished job or a gateway timeout with an outstanding worker produces `timeout_unknown`. Confirm CSI activity manually before retrying. Never infer termination from a gateway timeout.
3. Review `progress.log` and each verified batch's `results.json`. Only a completed job with `coverage_verified` true establishes full coverage. A failed job can still contain verified batches. A fresh start repeats work. In v2.6.0, use `start_bridge_design_job` for long runs and poll by ID. Background jobs retain the native deadline per batch. To stop one, request `cancel_bridge_design_job` and wait for a confirmed inactive state. Before cleanup, reconnect to the unchanged saved model and call `resume_bridge_design_job` with `name`, the failed or cancelled `job_id` and `confirm_execution` set to true. Poll the new ID. Only a contiguous verified prefix with matching inputs, plan and retained evidence can be reused. Jobs marked `timeout_unknown` cannot be resumed.
4. Archive any BDBs you need. To remove unchanged recorded scratch models and sidecars, call `cleanup_bridge_design_job` with the exact `job_id` and `confirm_destructive` set to true. This requires risk level 4 or higher. Cleanup preserves JSON evidence, logs and unrelated files. Active jobs, uncertain state, unreadable manifests, linked paths and changed recorded files block cleanup. Check `cleaned_utc` before using saved model paths.

The controlled test `dotnet run --project RegressionTests -c Release -- --batch-interrupt csibridge` sets a one-second native deadline on a disposable model. It checks the stopped process outcome, incomplete coverage and source bytes.

### v2.4.4 recovery validation

On 2026-12-20 CSiBridge 27.1.0.3731 completed 16 batches on the same three fixture types. Each job retained a versioned manifest and 24 successful status rows per batch. The saved output hashes matched the files after all workers closed.

| Fixture | Verified batches | Native seconds | Job seconds | Other job time (s) | v2.4.3 other time (s, approximate) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Box | 5 | 367.9 | 498.9 | 131.0 | 59.3 |
| Tee | 5 | 197.3 | 315.3 | 118.0 | 64.8 |
| Precast | 6 | 383.8 | 519.6 | 135.8 | 68.1 |

Other time includes preparation, hashing, startup, read-back and shutdown. Job timing starts at manifest creation. The earlier timings started at tool invocation. These single runs do not isolate licensing latency. Immediate verification took more time outside native design, but it preserved completed batches before the next process started.

A one-second native deadline stopped a disposable box run. The gateway reported failure with exit code and job ID, retained the source bytes and returned incomplete coverage. Cleanup removed 153 recorded files while retaining an unrelated test file and diagnostics. Preparation and read-back interruption, storage limits, missing executables, license denial and manifest corruption are covered separately by offline tests.

### v2.4.3 development validation

On 2026-12-20 the development build based on v2.4.2 ran the same 24 m fixtures on CSiBridge 27.1.0.3731 with AASHTO LRFD 2020 and kN_m_C. The following rows describe successful runs only.

| Fixture | Batches | Successful status rows | Native seconds | Seconds to last verification |
| --- | ---: | ---: | ---: | ---: |
| Concrete box | 5 | 120 | 212.7 | 272 |
| Concrete tee | 5 | 120 | 167.2 | 232 |
| Precast I | 6 | 144 | 518.9 | 587 |

Each snapshot contained 23 files. Independent read-back confirmed snapshot hashes and sizes, all 16 output BDB hashes, schema versions, source evidence and row counts. The harness checked unchanged source bytes. An earlier box attempt failed during read-back before the null Step correction. One tee attempt stalled in native batch 3 and timed out at 300 seconds. A fresh tee run passed without extending the deadline. The cause of the stall remains unknown.

Run the offline regression suite for injected source changes, missing and stale files, identity and factor mismatches, unchanged outputs and invalid rows. To replay saved numerical tables only, run `dotnet run --project RegressionTests -c Release -- --check-bridge-tables <job-folder>`. Replay accepts the original flat exports and schema 2. It does not verify source provenance or compare numerical values with reference designs.

### v2.4.2 live batch validation

On 2026-12-20 the local Release build with the v2.4.2 changes (base d85befc, version still 2.4.1) passed all three commands above on CSiBridge 27.1.0.3731 using out-of-process COM. The MCP harness waited up to 1,820 seconds per response. The gateway allowed 1,800 seconds per tool call and each native design had 300 seconds. Installed client deadlines were outside this test.

| Fixture | Batches | Unique assignments | Successful station rows | Native total (s) | Longest batch (s) | Time to last verification (s) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Concrete box | 5 | 14 | 120 | 159.2 | 63.0 | 212 |
| Concrete tee | 5 | 14 | 120 | 181.4 | 53.9 | 237 |
| Precast I | 6 | 104 | 144 | 279.2 | 53.3 | 339 |

The last column measures time from the batch tool invocation through the last verification log entry. Precast exceeded the former gateway budget by 39 seconds despite every native design finishing within its own deadline. All 16 saved result files matched their summary row counts. All source BDBs remained byte-identical. These checks establish completion and coverage only.

### v2.4.1 baseline

The v2.4.1 live MCP tests on CSiBridge 27.1.0 verified the following results. Native design times exclude preparation and read-back. Timings vary with machine load.

| 24 m fixture | Batches | Unique request and set pairs | Successful station status rows | Seconds per batch | Total native seconds |
| --- | ---: | ---: | ---: | ---: | ---: |
| Concrete box | 5 | 14 | 120 | 32.1–106.0 | 253.3 |
| Concrete tee | 5 | 14 | 120 | 20.7–81.6 | 196.1 |
| Precast I | 6 | 104 | 144 | 40.1–95.6 | 391.7 |

All 48 requests across the copies returned status 4. Each request produced results at eight station sides, with status 0 at each. The original files were byte-identical after the tool returned. This is why the 300-second default gateway deadline can be too short even when every native batch finishes within its own limit.

The original unpartitioned desktop tests spent extended time in flexure demand preparation. The native process continued using CPU while its window stopped responding. The workaround reduces the combination list for each run. It does not change the vendor processor or demonstrate that an unsplit design will finish.

### Follow-up retests after v2.4.0

**ETABS 22.7 cold reopen.** In the temporary model, passing the current EDB path to `File.Save` after solving removed the `.Y_` file, cleared the lock and reset the finished case. The next open printed a `BufferFileIn` warning. The source fix uses ETABS’s empty filename argument only for an existing active EDB. This also covers saves before automatic checkpoints. New files and Save As keep explicit destinations. The test now requires a nonempty sidecar, a locked model after cold reopen and saved FX and MY values of −10 and −30 before running the solver again. Reanalysis is still necessary if earlier saves already removed results. Never fabricate or copy a sidecar from another model.

**Hidden CSI sessions.** The source gateway snapshots an existing csix registration before a hidden start when the product is closed. On an explicit `disconnect(close_app=true)` it waits for shutdown and restores only a removed registration or a reset discovery flag and cleared info, provided the DLL still exists and unrelated plugin entries have not changed. Check `plugin_registration` in the disconnect response. Visible, attached, concurrent or externally closed sessions may require [manual repair](setup.md#plugin-registration). Settings recovery does not test native menu loading.

**Concrete bridge timeouts.** Use the following opt-in tests for a quick check of result availability. Each builds a disposable 24 m fixture, keeps only `DSet-1` for each of the three requests and limits stations to 11.9–12.1 m. The harness reads back the scope, checks completion and looks for flexure, shear and stress output at station 12 m. Full design commands retain their original scope.

```powershell
dotnet run --project RegressionTests -c Release -- --sample-box csibridge
dotnet run --project RegressionTests -c Release -- --sample-tee csibridge
dotnet run --project RegressionTests -c Release -- --sample-precast csibridge
```

A successful sample confirms execution and retrieval only. In these default fixtures the first box and tee shear rows had demand/capacity ratios above 5 and the first flexure rows reported zero positive resistance. Review reinforcement and the complete design separately. Excluded cuts can appear as status 53. A box shear retest with all five demand sets at the same station exceeded 145 seconds.

See [in-process plugins](#in-process-plugins) for the native menu test scope.

## Live solver regression tests

The commands below launch CSI applications. Run them only on Windows with the matching CSI products installed and licensed. Each command launches a new hidden application through MCP, creates a temporary 3 m cantilever, saves and reopens it, and runs two static analyses. The second run unlocks the model and replaces the load. The test checks the base force and moment, repeat queries without filters, and the force envelope. It requests shutdown of its own instance and removes the temporary model after disconnection.

```powershell
foreach ($product in 'csibridge','sap2000','etabs') {
    dotnet run --project RegressionTests -c Release -- --inspection $product
}
dotnet run --project RegressionTests -c Release -- --live csibridge
dotnet run --project RegressionTests -c Release -- --live sap2000
dotnet run --project RegressionTests -c Release -- --live etabs
```

For `get_results` and `summarize_results`, pass `cases` or `combos` to select output temporarily. Omitting both or supplying empty lists preserves the current CSI selection.

The advanced suite applies a horizontal force and axial compression, runs a P-delta case, extracts eigenmodes and runs a uniform response spectrum. ETABS uses a one-story grid and a mass source that includes additional point masses. Run these from the repository root.

```powershell
dotnet run --project RegressionTests -c Release -- --advanced csibridge
dotnet run --project RegressionTests -c Release -- --advanced sap2000
dotnet run --project RegressionTests -c Release -- --advanced etabs
dotnet run --project RegressionTests -c Release -- --bridge csibridge
dotnet run --project RegressionTests -c Release -- --design csibridge
dotnet run --project RegressionTests -c Release -- --design-full csibridge
dotnet run --project RegressionTests -c Release -- --design-slab csibridge
dotnet run --project RegressionTests -c Release -- --design-steel csibridge
dotnet run --project RegressionTests -c Release -- --audit-steel csibridge
dotnet run --project RegressionTests -c Release -- --design-u csibridge
dotnet run --project RegressionTests -c Release -- --design-precast csibridge
dotnet run --project RegressionTests -c Release -- --design-tee csibridge
dotnet run --project RegressionTests -c Release -- --design-flexure csibridge
dotnet run --project RegressionTests -c Release -- --design-shear csibridge
dotnet build PluginTests -c Release
dotnet run --project RegressionTests -c Release -- --plugin csibridge
```

The bridge suite builds a 24 m concrete box girder, generates default requests, solves the model, and checks a moving-load cut envelope. The design suites then close the model and use CSiBridge's documented `/B P /C` switches to run superstructure design and exit. They reopen the model and check request completion and result tables. `--design` isolates service stress on the temporary model. `--design-full` keeps the strength requests and allows 30 minutes. `--design-slab` uses a 12 m concrete flat slab with the default strength and service requests and allows five minutes for design. These checks verify execution and data retrieval. They cannot establish design adequacy.

`--audit-steel` deliberately omits staged cases and requires a warning and failed Mdnc audit. The separate flexure and shear runs retain only the selected box request. Set `CSIX_DESIGN_TIMEOUT_SEC` to 1–86400 to override the native batch deadline. The harness reports PID, request names, elapsed time, CPU and window title every 15 seconds. Ctrl+C during the batch or a timeout stops the launched design process tree. These controls apply only to disposable tests.

To repeat the numerical regression on the same CSiBridge 27.1.0 fixture, set `$env:CSIX_EXPECTED_M3 = '5446.3059'` and `$env:CSIX_EXPECTED_MRPOS = '14241.81'` before `--design-steel`. The checks use the MOVE1 cut envelope (absolute tolerance 0.1) and the first positive flexure table row (0.05) in the fixture’s kN and m units. These are prior solver outputs for comparison, not independent capacity calculations.

The 24 m composite steel I-girder (`--design-steel csibridge`, with `generate_nllc: true`) completed both `Strength` and `Service` requests with status 4 and populated all 11 AASHTO LRFD 2020 steel composite result tables. The steel U fixture returned nine tables and both requests completed. In earlier runs the 12 m flat slab completed all three requests (flexure, shear and service stress) and returned six design status rows, two flexure rows, four shear result rows and sixteen stress rows. The earlier service-stress box-girder fixture returned 16 status rows and 384 stress rows. Window-title tracing on the concrete tee-beam and full concrete-box strength fixtures confirmed CSiBridge's native AASHTO LRFD 2020 flexure processor was actively computing rather than blocked on a modal dialog. See the [bridge design limitations](../README.md#csibridge-design-coverage-and-limitations) for the scope of each check. The harness requires status 4 for every request and nonempty result tables.

The plugin integration test calls the real plugin entry point in a separate .NET 8 Windows Forms host. It passes a live CSiBridge model to the plugin and runs the static test over its named pipe. Test menu registration and native loading separately using the steps below.

Starting with v2.3.0, `run_analysis` requires `confirm_execution:true`. It fails if a requested or enabled case is absent or unfinished. Follow with [reaction verification](engineering.md#verify-a-result).

After solving a modal case, call `modal_summary` with `{"cases":["Modal"]}` using your case name. Each row gives the mode count, first period in seconds, first frequency in Hz and final cumulative translational mass ratios as fractions. The tool uses `Results.ModalParticipatingMassRatios` from the installed CSI API help. Check the model mass source and restraints if the solver reports no free mass.

## Timeouts and safe retries

- `--tool-timeout-sec` defaults to 300 seconds for MCP and CLI tools. Zero disables the tool deadline. Each CHM extraction also has a 120-second limit.
- Expired queued work is skipped. The gateway requests cancellation of active Windows COM calls and disconnects stalled pipes. CSI may finish a request it already received. Check the model before retrying a timed-out change.
- For a mutating MCP `tools/call`, supply a unique string `operation_id` in `arguments`. Reuse it only for the same request. Concurrent duplicates return `DUPLICATE_OPERATION`. The server remembers the last 500 completed outcomes, including errors, per process. A restart clears this history. Batch steps share the outer deadline. Use the ID on the outer call.
- Recent ledger queries read backward from the end of the JSONL file. Integrity verification still scans the complete file.

## In-process plugins

The [installer](setup.md#plugin-registration) registers the bundled plugins by default. If you extracted the v2.4.4 ZIP, skip the build commands. For source builds, use the gateway and plugins from the same checkout. Each plugin requires the .NET 8 Windows Desktop targeting pack and its matching local CSI API library.

```powershell
dotnet build CSiBridge.Mcp -c Release
dotnet build CSiBridge.Plugin -c Release
dotnet build SAP2000.Plugin -c Release
dotnet build ETABS.Plugin -c Release
```

| Target | Installation directory override | DLL to register |
| --- | --- | --- |
| CSiBridge 27 | `CSIBRIDGE_DIR` | `CSiBridge.Plugin\bin\Release\net8.0-windows\CSiBridge.Plugin.dll` |
| SAP2000 27 | `SAP2000_DIR` | `SAP2000.Plugin\bin\Release\net8.0-windows\SAP2000.Plugin.dll` |
| ETABS 22 | `ETABS_DIR` | `ETABS.Plugin\bin\Release\net8.0-windows\ETABS.Plugin.dll` |

For a custom installation, set the appropriate environment variable before building, for example `$env:SAP2000_DIR = 'D:\CSI\SAP2000 27'`. The full release packaging script requires all three SDK libraries. It excludes proprietary CSI binaries.

1. Use the installer or point your client at `csix\csix.exe` from the ZIP (source build: `CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe`) with the appropriate `--product` argument. Restart the client.
2. For manual registration only, open **Tools → Add/Show Plugins** in SAP2000 or ETABS, or **Advanced → Tools → Add/Show Plugins** in CSiBridge. Select the matching DLL in its product folder as a .NET plugin. After either installation method, launch **csix MCP** from the Tools menu when you want to activate it.
3. Leave the MCP Host window open. Call `connect` with `{"mode":"attach","pid":1234}`, replacing 1234 with the process ID shown in that window. Check the returned product, PID and model path.
4. Look for `transport: "in-process-pipe"`. If you see `out-of-proc-com`, confirm the gateway build, plugin and PID match, disconnect and attach again. A connection made before plugin startup stays on COM until you reconnect.
5. Disconnect the client and close the MCP Host window to stop the plugin. The gateway cannot close a plugin-hosted CSI session.

The native smoke checks used the installed v2.3.1 plugin binaries and the v2.3.2 gateway. In each application, the Tools menu opened the host and PID-specific attachment returned the expected temporary model, units and `in-process-pipe`. ETABS reported the `.$et` working path on attachment. After comparing manual registration with installer output, we verified that ETABS retained the corrected registration on restart. The plugin then reported the reopened `.edb` file. On 2026-12-22 the released v3.0.0 plugins were started from the Tools menu in SAP2000 27.1.0, CSiBridge 27.1.0 and ETABS 22.7.0. Each attached over `in-process-pipe` and returned a base reaction of -10 for a lateral load of 10. SAP2000 and ETABS cleared `m_found` on exit, and their plugins still started after reopening. The separate `--plugin csibridge` harness exercises the plugin entry point outside the native menu.

### CSiBridge plugin

For a native smoke test, use a new, empty CSiBridge session. Pass the PID from the MCP Host window to `connect` in attach mode and verify both PID and transport before editing. In a temporary kN-m model, fix the base of a 3 m vertical frame and apply 10 kN along global X at the top. Save and solve the case. Check `get_results` with `function="base_react"` for FX of −10 kN and ParamMy of −30 kN·m. Disconnect and close the host window to verify the plugin completion callback.
