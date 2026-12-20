# csix-mcp development roadmap

Baseline: [v2.4.1 · d85befc](https://github.com/swiftxzs/csix-mcp/tree/d85befc). Priorities and release targets are proposals.

**First fix the timeout mismatch.** The precast test spent 391.7 seconds in native design alone. The installer sets a 300-second deadline for the entire gateway operation. A fresh installation can cancel a healthy run before verification begins.

**The main engineering question remains open.** Do the separate batch envelopes reproduce the governing values of a single uninterrupted design? Establish that before presenting a combined report as equivalent.

## What already works

The [live tests](verification.md#batched-superstructure-design) used temporary 24 m bridges in CSiBridge 27.1.0 with AASHTO LRFD 2020. Native times exclude preparation and read-back.

| Model | Batches | Unique request and demand-set pairs | Successful station status rows | Native seconds |
| --- | ---: | ---: | ---: | ---: |
| Concrete box | 5 | 14 | 120 | 253.3 |
| Concrete tee | 5 | 14 | 120 | 196.1 |
| Precast I-girder | 6 | 104 | 144 | 391.7 |

The existing tool partitions demands, retains nested combination dependencies, logs progress and checks saved results at eight station sides per request. Source BDBs stayed byte-identical. These checks establish result availability. Structural adequacy still requires engineering review.

## Verification levels

Report these outcomes separately. Structural adequacy remains an engineering decision.

| Level | Evidence required |
| --- | --- |
| Execution verified | Each requested native run completed successfully and saved fresh output. |
| Coverage verified | All planned assignments are accounted for. Every required request, station side and applicable numerical field passes validation. |
| Numerical equivalence verified | Governing results agree with an uninterrupted reference within approved tolerances for the tested configuration. |

The v2.4.1 tests above verified availability under the existing checks. The proposed numerical coverage checks and reference comparisons remain open.

## P0 · Reliability

### v2.4.2 · Align client and gateway deadlines

- [x] Add an opt-in CSiBridge long-run mode to [install.ps1](../install.ps1). Keep other products’ defaults. Use the following initial budgets for the measured fixtures.

| Deadline | Current default | Proposed long-run setting |
| --- | ---: | ---: |
| Codex client | 600 s | 2,100 s |
| Gateway, including preparation and read-back | 300 s | 1,800 s |
| Each native design | 300 s | 300 s |
| Codex startup | 30 s | 30 s |

- [x] Update installer-managed client and gateway settings together. Preserve custom arguments and explicit deadlines. Flag conflicts when the installer cannot safely distinguish a custom value from a default.
- [x] Show the effective gateway deadline and any known client limit in `configuration_doctor`. Distinguish unknown limits from disabled deadlines. Warn before execution when a client may expire first or a planned run is likely to exceed the available budget. The planner permits up to 64 partitions.
- [x] Report the current batch, elapsed time and remaining gateway budget. Explain the separate deadlines and manual client settings in [setup](setup.md).

**Local verification (2026-12-20)** - Release build, offline regression suite and isolated Windows PowerShell installer tests passed. The simulated clock covered four 200-second batches, cumulative gateway expiry and a stalled batch. All three [live batch fixtures](verification.md#v242-live-batch-validation) passed on CSiBridge 27.1.0.3731. Precast reached final verification at 339 seconds. The harness used MCP directly. Installed client timeouts remain untested. The installer warns that it treats existing 300/600-second settings as defaults. Claude client limits remain unknown.

**Release gate** — Test fresh installs, upgrades, custom settings and repeat installs in isolated Codex, Claude Code and Antigravity profiles. With a fake clock, verify that several healthy batches totaling over 600 seconds finish in long-run mode, a stalled batch hits its own deadline and the gateway still enforces its total budget. Test unknown client limits and conflicting settings.

### v2.4.3 · Verify source integrity and numerical coverage

- [ ] In [BridgeBatches.cs](../CSiBridge.Mcp/BridgeBatches.cs), fingerprint the saved BDB and inventory its analysis files with sizes and content fingerprints. Record bridge, CSI build, code, units, request types, stations, demand assignments and combination dependencies including factors.
- [ ] Compare the source inventory before and after copying, verify copied bytes and check reopened inputs against the approved plan before design. Independently check analysis lock, required case completion and available evidence linking the analysis to the model. Leave coverage unverified when freshness cannot be established.
- [ ] Define required fields and row identities per result family. Detect missing, duplicate or nonfinite results while allowing documented inapplicable fields. Retain status, station and output freshness checks. Include source identity, units and schema version in exports.

**Release gate** — Test missing and stale sidecars, a changed source during copying, altered factors, mismatched code or units, unchanged output, missing girder rows and invalid numeric fields. Identify the affected input or batch. Reject inconsistent inputs before design and never mark invalid output verified.

### v2.4.4 · Preserve evidence and recover from interruptions

- [ ] Write a versioned job manifest before preparation. Persist the plan, source identity, batch paths, process identity, elapsed time, exit code, failed step and verification outcome. Write updates atomically.
- [ ] Track `pending`, `preparing`, `running`, `verifying`, `verified`, `failed`, `cancelled` and `timeout_unknown`. Report the job path and last verified batch even when the gateway times out. Distinguish confirmed process termination from a COM call that may still finish.
- [ ] Benchmark immediate per-batch verification against the current final read-back pass. Measure CSI startup and license overhead. Prefer immediate verification when feasible and persist each verified result as soon as available.
- [ ] Estimate scratch space before copying. Report insufficient storage, unavailable licenses and native startup failures with recovery steps. Limit explicit cleanup to inactive folders created by the job. Block cleanup while process ownership or activity is uncertain.

**Release gate** — Interrupt preparation, native execution and read-back separately. Simulate disk exhaustion, license denial and failed startup. Verify that completed evidence survives, partial jobs never report complete coverage and cleanup preserves the source, unrelated files and other CSI sessions.

## P1 · Engineering validation and job management

### v2.5.0 · Compare batches with uninterrupted reference designs

- [ ] Create small reinforced box, tee and precast I fixtures with interior cuts and multiple demand sets. Use identical saved inputs in standalone CSiBridge and the batch tool. Record CSI build, code, units, fixture identity and actual partition membership.
- [ ] Agree on field-specific governing rules, units, absolute and relative tolerances, rounding and tie handling before comparison. Retain the original request, demand-set and combination identities.
- [ ] Compare positive and negative flexure extrema and associated resistance, shear demand, resistance and controls, and service stress extrema by request, station, side, girder and applicable section point. Include interior and exterior girders, repeated service assignments, nested combinations, ties, near ties and unit conversions.

| Comparison run | Required variation |
| --- | --- |
| Reference | One uninterrupted standalone design per fixture |
| Partition size | Exercise sizes 1, 2, 4 and 8 where supported through the test harness. Include the production default and ensure each fixture exercises a genuine split. |
| Demand order | Reorder identical assignments and repeat comparisons against the same reference. |

- [ ] Track slow desktop cases separately with build, case and combination counts, timings and reproduction steps for a vendor report.

**Release gate** — Publish the matrix for all three families with measured differences and a matched, mismatched or unverified outcome for each comparison. Record unsupported variations and reasons. A reference timeout remains unverified. Limit equivalence claims to configurations that passed.

### v2.5.1 · Export traceable governing results

**Dependency** — Enable combined reporting only for result families and configurations that passed the v2.5.0 comparisons.

- [ ] Apply the validated governing rules. Keep associated demand and resistance from the controlling row and report tied controls. Deduplicate repeated service assignments without losing distinct combinations.
- [ ] Trace every control to its request, demand set, combination, station, side, girder, applicable section point, units, batch, file, table and source row. Include verification status.
- [ ] Export versioned JSON and spreadsheet-safe CSV. Keep native BDBs separate. For incomplete comparisons, provide clearly labeled diagnostic results and withhold the combined report.

**Release gate** — Test repeated assignments, ties, sign changes, zero resistance, decimal commas, missing rows and mixed units. Trace every reported control back to its native result. Missing required data blocks a complete report.

### v2.6.0 · Resume verified work

**Dependencies** — Use the v2.4.3 source checks and v2.4.4 job manifest.

- [ ] Add start, status, cancel and resume operations with job IDs. Limit access to the current user’s jobs.
- [ ] Revalidate retained outputs against source fingerprints, CSI build, schema and plan before reuse. Resolve uncertain process state before restarting work.
- [ ] Keep sequential execution as the default. Benchmark memory, disk and license use before offering parallel jobs.

**Release gate** — Restart the client midway through a test and resume without repeating verified work. Changed inputs or corrupted results invalidate reuse. Cancelling one job cannot stop another.

## P2 · v2.7.0 and later · Expand supported designs

Prioritize selected ranges, additional codes and multiple bridges. Defer steel batching until staged dependencies have been validated. SAP2000 and ETABS regression checks apply from v2.4.2 onward.

| Product | Next development work | Evidence required |
| --- | --- | --- |
| CSiBridge | Extend the single-bridge, three-request, full-length scope to selected ranges, multiple bridges and additional codes one feature at a time. | Reference comparisons for each new configuration. Unsupported combinations fail before launch. |
| CSiBridge steel | Preserve staged Mdnc and Mdc dependencies when evaluating future batching support. | Staged steel I and U fixtures plus rejection of missing or ambiguous demands. |

## Cross-product checks for every release

| Product | Regression check | Evidence required |
| --- | --- | --- |
| SAP2000 | Check plugin visibility and discovery after hidden shutdown and native restart. | Matching DLL version, visible menu entry and PID-specific in-process attachment. |
| ETABS | Repeat cold reopen and plugin persistence checks on supported builds. | Saved analysis files, lock, units, geometry and reference reactions survive reopening. |
| All three | Separate package checks, offline MCP handshakes and native plugin acceptance in the release matrix. | Record product build, gateway and DLL versions, transport, test date and result. Mark untested combinations explicitly. |

## Release checklist

- [ ] Check MCP tool names, arguments and response fields against the previous release. Test older manifests and exports. Document migrations and reject incompatible schemas with an actionable error.
- [ ] Record preparation, native execution, verification, total time, peak memory and scratch disk use for comparable fixtures. Investigate regressions against the previous measured build.
- [ ] Run the offline [regression suite](../RegressionTests/EngineeringChecks.cs) and [installer checks](../RegressionTests/InstallerChecks.cs). Verify full and restricted tool inventories.
- [ ] Schedule licensed live checks separately on disposable models. Follow the [verification guide](verification.md) for changed workflows.
- [ ] Document measured results, outstanding limitations and migration steps. Clearly label synthetic examples.
- [ ] Verify the commit build, packaged installer, all four binary versions, ZIP checksum and GitHub release attestation.
