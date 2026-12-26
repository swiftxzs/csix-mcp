# csix-mcp development roadmap

**Current baseline** - v3.2.2 hardens invariant-culture numeric conversion (`CA1305`), fixes `SapDiagnostics` cleanup exception masking (`CA2219`) and `review_model` progress totals, upgrades `Tomlyn` to 2.11.6, adds Cursor & VS Code installer/doctor support plus Claude Desktop doctor checks, returns MCP `initialize` `instructions`, and updates `SKILL.md`. See [published verification and bridge diagnostics](verification-data/README.md). The v2.5.0 package predates the per-batch exporter.

**Verification policy** - Use half the last printed unit of a published CSI reference where available. Label other comparisons provisional and keep unverified combined bridge reports disabled. Published numerical checks and uninterrupted bridge design comparisons are independent. See [development evidence and reproduction steps](verification-data/README.md).

| Target | Deliverable | Priority |
| --- | --- | --- |
| v2.4.3 | Source integrity and numerical coverage | Completed |
| v2.4.4 | Interruption recovery | Completed |
| v2.5.0 | First published reference comparisons and bridge partition tests | Implemented, bridge equivalence unverified |
| v2.5.1 | Traceable per-batch controls | Implemented, combined reporting withheld |
| Later v2.5.x patches | Force envelopes and revision comparisons | High |
| v2.6.0 | Sequential job recovery | [Validation record](verification.md#v260-bridge-recovery) |
| v2.6.1 | [Staged construction validation](verification.md#v261-staged-construction) | Implemented and tested |
| v2.6.2 | [Moving load and prestress audits](verification.md#v262-load-audits) | Implemented and tested |
| v2.6.3 | [Request diagnostics and per-batch envelopes](verification-data/README.md#v263-box-partition-review) | Combined reporting withheld |
| v2.6.4 | [SAP2000 diagnostics](verification.md#v264-sap2000-diagnostics) | Implemented with partial live coverage |
| v2.6.5 scope | ETABS story and diaphragm diagnostics | Included in v2.7.0 |
| v2.7.0 | [Frame projections, quantity coverage and verification exports](verification.md#v270-inspection-and-reports) | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v2.7.0) |
| v2.7.x scope | Window capture, highlighting, overlap quantities, report formats and bridge scope | Included in v3.0.0 |
| v2.8.x scope | Streaming exports, result reuse and benchmarks | Included in v3.0.0 |
| v3.0.0 | [Cross-product review with explicit capability limits](verification.md#v300-cross-product-review) | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.0.0) |
| v3.0.1 | Plugin registration checks and recovery after a normal CSI exit | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.0.1) |
| v3.1.0 | Compact profile, MCP images/progress/cancel, scaled views, screening, review diffs and dynamic CSI discovery | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.1.0) |
| v3.2.0 | Frame overlays, ETABS WGC capture, full live equilibrium, multi-sheet numeric reports, unified mode and multi-client plugin pipe | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.2.0) |
| v3.2.1 | 6-DOF live equilibrium + local frame loads, unified-mode docs/doctor consistency and live HUD progress | [Release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.2.1) |
| v3.2.2 | Invariant-culture safety, `SapDiagnostics`/`review_model` fixes, Tomlyn 2.x, Cursor/VS Code/Claude Desktop support and MCP `instructions` | Patch |

## What already works

The v2.4.1 [live tests](verification.md#batched-superstructure-design) used temporary 24 m bridges in CSiBridge 27.1.0 with AASHTO LRFD 2020. Native times exclude preparation and read-back.

| Model | Batches | Unique request and demand-set pairs | Successful station status rows | Native seconds |
| --- | ---: | ---: | ---: | ---: |
| Concrete box | 5 | 14 | 120 | 253.3 |
| Concrete tee | 5 | 14 | 120 | 196.1 |
| Precast I-girder | 6 | 104 | 144 | 391.7 |

The existing tool partitions demands, retains nested combination dependencies, logs progress and checks saved results at eight station sides per request. Source BDBs stayed byte-identical. These checks establish result availability. Structural adequacy still requires engineering review.

### Existing tools and remaining gaps

Use the [v2.4.3 inventory](tools.md) and [inspection implementation](../CSiBridge.Mcp/StructuralTools.cs) before adding tool names. The following are registered in the full profile. Coverage varies by object and product.

| Existing tools | Scope and proposed extension |
| --- | --- |
| `query_objects`, `get_object_properties` | Joint, frame and area inspection with selected assignments and loads. Story filtering requires ETABS. Add explicit connectivity and document unsupported loads. For `inspect_model_region`, distinguish any joint inside, full containment and geometric intersection. Test a crossing frame with both ends outside. |
| `audit_structural_model`, `check_connectivity`, `find_duplicate_objects`, `find_unconnected_objects` | Extend frame and area topology checks to partial overlaps and supported links. Test intentional coincident joints and separate substructures before labeling potential errors. |
| `check_restraints`, `check_load_assignments`, `check_load_combinations` | Add releases and broader load coverage. Retain factor, reference and cycle checks. Restraint flags alone cannot establish stability. |
| `get_solver_diagnostics`, `get_design_summary` | Distinguish inaccessible tables, no results, incomplete cases and failed checks. Preserve native messages and identify recognized ratio columns. |
| `configuration_doctor`, `health`, `status` | Extend registration and version diagnostics with actionable plugin connection failures. Keep offline discovery separate from confirmed live attachment. |

Design references supplied for review include [rvt-mcp inspection and export](https://github.com/bimwright/rvt-mcp#tools), [dwg-mcp spatial queries and workflows](https://github.com/bimwright/dwg-mcp#tools) and [csi-mcp validation examples](https://github.com/rclab-auth/csi-mcp/tree/main/validation). Verify each proposed feature against the target CSI interface. Use the original published CSI examples as numerical references.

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

- [x] In [BridgeBatches.cs](../CSiBridge.Mcp/BridgeBatches.cs), fingerprint the saved BDB and inventory its analysis files with sizes and content fingerprints. Record bridge, CSI build, code, units, request types, stations, demand assignments and combination dependencies including factors.
- [x] Compare the source inventory before and after copying, verify copied bytes and check reopened inputs against the approved plan before design. Independently check analysis lock, required case completion and available evidence linking the analysis to the model. Leave coverage unverified when freshness cannot be established.
- [x] Define required fields and row identities per result family. Detect missing, duplicate or nonfinite results while allowing documented inapplicable fields. Retain status, station and output freshness checks. Include source identity, units and schema version in exports.

**Development checks** - [Live results and limitations](verification.md#v243-development-validation) cover the three supported fixture families. Source verification requires a same-session analysis and in-place save. Girder coverage compares observed girder sets and cannot identify a girder omitted from every result table. One native tee timeout remains unexplained.

**Release gate** — Test missing and stale sidecars, a changed source during copying, altered factors, mismatched code or units, unchanged output, missing girder rows and invalid numeric fields. Identify the affected input or batch. Reject inconsistent inputs before design and never mark invalid output verified.

### v2.4.4 · Preserve evidence and recover from interruptions

- [x] Write a versioned job manifest before preparation. Persist the plan, source identity, batch paths, process identity, elapsed time, exit code, failed step and verification outcome. Write updates atomically.
- [x] Track `pending`, `preparing`, `running`, `verifying`, `verified`, `failed`, `cancelled` and `timeout_unknown`. Report the job path and last verified batch even when the gateway times out. Distinguish confirmed process termination from a COM call that may still finish.
- [ ] Benchmark immediate per-batch verification against the current final read-back pass. Measure CSI startup and license overhead. Prefer immediate verification when feasible and persist each verified result as soon as available.
- [x] Estimate scratch space before copying. Report insufficient storage, unavailable licenses and native startup failures with recovery steps. Limit explicit cleanup to inactive folders created by the job. Block cleanup while process ownership or activity is uncertain.

**Local evidence** - [Recovery test results](verification.md#v244-recovery-validation) include per-batch read-back and native interruption. Startup and license time have not been isolated from the other overhead.

**Release gate** — Interrupt preparation, native execution and read-back separately. Simulate disk exhaustion, license denial and failed startup. Verify that completed evidence survives, partial jobs never report complete coverage and cleanup preserves the source, unrelated files and other CSI sessions.

## P1 · Engineering validation and job management

### v2.5.0 · Establish published numerical baselines

- [x] Inventory official CSI verification problems by product and build. Record example ID, source document, edition, page or table, model provenance, input units, solver settings and expected values. Use local example paths or reproducible model builders when redistribution is unavailable.
- [x] Start with a static fixture for each supported product. Check displacements, reactions, member forces and moments at specified locations. Add eigenvalues and natural periods with documented mode matching. For response spectra record damping, scaling, modal combination and directional combination.
- [x] Define absolute and relative tolerances per quantity before execution. Normalize units, coordinate systems, station locations and signs. For finite values accept `abs(actual - reference) <= abs_tol + rel_tol * abs(reference)`. Test zero references, rounding boundaries, missing rows, invalid values and deliberate mismatches.
- [x] Maintain separate baselines by product, build and example revision. Never replace expected values with measured outputs automatically. Keep synthetic tests separate from published examples.

**Release gate** - Publish a versioned machine-readable comparison table and a human-readable summary. Include expected and actual values, units, differences, tolerances and evidence links per check. Require a passing static example for each product claimed as verified. Report missing evidence or unavailable builds as unverified. Keep discrepancies visible even when batch and uninterrupted runs agree.

### v2.5.0 · Compare batches with uninterrupted reference designs

- [x] Create small reinforced box, tee and precast I fixtures with interior cuts and multiple demand sets. Use identical saved inputs in standalone CSiBridge and the batch tool. Record CSI build, code, units, fixture identity and actual partition membership.
- [x] Use published CSI precision where available. Otherwise use provisional exact displayed extrema, retaining request, demand set, combination, concurrent resistance and all ties. Withhold combined reports pending independent verification of governing rules and precision.
- [x] Compare positive and negative flexure extrema and associated resistance, shear demand, resistance and controls, and service stress extrema by request, station, side, girder and applicable section point. Include interior and exterior girders, repeated service assignments, nested combinations, ties, near ties and unit conversions.

| Comparison run | Required variation |
| --- | --- |
| Reference | One uninterrupted standalone design per fixture |
| Partition size | Exercise sizes 1, 2, 4 and 8 where supported through the test harness. Include the production default and ensure each fixture exercises a genuine split. |
| Demand order | Reorder identical assignments and repeat comparisons against the same reference. |

- [x] Track slow desktop cases separately with build, case and combination counts, timings and reproduction steps for a vendor report.

**Release gate** — Publish the matrix for all three families with measured differences and a matched, mismatched or unverified outcome for each comparison. Record unsupported variations and reasons. A reference timeout remains unverified. Limit equivalence claims to configurations that passed.

The [v2.5.0 comparison matrix](verification-data/README.md#additional-partition-sizes) covers sizes 1, 2, 4 and 8. Reversing assignment order preserved every reduced size-1 observation. Partitioned runs exposed additional ties and different controllers. See the [standalone exceptions](verification-data/slow-bridge-runs.md). Combined reporting remains disabled.

### v2.5.1 · Export traceable governing results

**Dependency** — Enable combined reporting only for result families and configurations that passed the v2.5.0 comparisons.

- [x] Preserve concurrent demand and resistance, exact displayed ties and distinct combinations in [per-batch diagnostics](tools.md#export-bridge-diagnostics-from-a-retained-job). Deduplicate repeated service assignments while retaining all source references.
- [x] [Independently test cross-batch governing rules and displayed precision](verification-data/README.md#v251-independent-control-audit). The evidence failed the equivalence gate. Keep combined reports disabled until governing identities and precision are verified.
- [x] Trace every control to its request, demand set, combination, station, side, girder, applicable section point, units, batch, file, table and source row. Include verification status.
- [x] Export versioned JSON and spreadsheet-safe CSV. Keep native BDBs separate. For incomplete comparisons, provide clearly labeled diagnostic results and withhold the combined report.

**Release gate** — Test repeated assignments, ties, sign changes, zero resistance, decimal commas, missing rows and mixed units. Trace every reported control back to its native result. Missing required data blocks a complete report.

### v2.5.2 · Critical results and revision comparisons

- [x] Extend `get_results` and `summarize_results` with `get_critical_results` and `get_force_envelope`. Preserve signed extrema, ties, member, station, local axis, case or combination and step. Keep concurrent force components from the same controlling row.
- [x] [Check supplied linear static inventories](tools.md#check-a-static-inventory) against expected IDs by group. Trace forces and moments in global axes about one origin, including self-weight and distributed loads. Withhold a balanced assessment for unchecked or incomplete inventories.
- [ ] Establish inventory completeness from CSI source data for supported cases. Reject unsupported contributions before any model-level equilibrium claim.
- [ ] Build `compare_models` and `compare_analysis_results` on the existing snapshot and diff tools. Compare geometry, assignments, loads and results with explicit object matching, units and case mapping. Flag ambiguous or unmatched objects.

**Acceptance** - Verify against known extrema, an intentionally unbalanced fixture and a revision with renamed members, changed loads and a removed case. Reproduce each control from its source row.

### v2.6.0 · Resume verified work

The development build includes sequential start, status, cancel and explicit resume. It checks source identity, partition membership, retained files and result schema. The following gates apply to the release candidate.

| Order | Work | Acceptance evidence |
| --- | --- | --- |
| 1 | Validate deadlines on disposable box, tee and precast models. | Record preparation, native and verification times. Confirm six fast batches run without a warning, a short gateway warns once, and a one-second native limit stops the launched process. |
| 2 | Exercise recovery across client and gateway restarts. | Run `--batch-restart csibridge` for cancellation and reuse. Separately close and reopen the controlling client, reconnect to the unchanged model and resume a stopped job. Verify a new job ID, matching hashes, no repeated verified designs, complete coverage and unchanged source bytes. |
| 3 | Test failure isolation. | Change one input, build, partition, sidecar, schema or result at a time. Reject mismatches. Keep unknown worker state blocked. Check cancellation by job ID and prevent concurrent cleanup during reuse. |
| 4 | Benchmark sequential execution and package the candidate. | Record peak memory, disk use, license usage and elapsed time by family. Run offline tests, the reference matrix, all three product smoke tests and packaged installer checks. Publish supported versions and recovery instructions with the evidence. |

Keep execution sequential for 2.6.0. Defer parallel workers until resource use and license availability are established. Keep combined bridge reporting disabled pending independent equivalence checks.

### v2.6.x · Product-specific engineering tools

Prioritize bridge diagnostics after job recovery. Schedule SAP2000 and ETABS features independently as fixtures become available. Require an explicit standard and edition for code-dependent checks. Identify assumptions, missing inputs and applicable clauses for engineering review.

| Product | Proposed scope | First acceptance test |
| --- | --- | --- |
| CSiBridge | `audit_moving_loads`, `audit_prestress` | Detect broken lane, vehicle or class references and unavailable tendon loss parameters. |
| CSiBridge | `get_bridge_design_status`, `get_bridge_design_diagnostics`, `get_bridge_design_results`, `get_bridge_envelope`, `get_bridge_rating_results` | Map request status and messages to missing demands. Trace flexure, shear, stress, utilization and rating rows to native tables. Gate combined station, span and girder controls on v2.5 comparisons. |
| SAP2000 | Frame and truss generation, cable and tension-only inspection, steel and concrete design summaries | Preview generation, require confirmed writes and read back geometry, releases and assignments on a disposable fixture. Compare design summaries with native tables. |
| SAP2000 | Hinge states, buckling modes, pushover curves and time-history envelopes | Match the native case, mode or step, time, control joint, units and sign. Preserve failed convergence status. |
| ETABS | Story drift, shear, overturning, stiffness, mass and rigidity centers, diaphragm audits and modal mass participation | Reconcile native story tables, elevations, directions, diaphragm IDs and missing floors. |
| ETABS | Soft-story and torsional irregularity screening, pier and spandrel design summaries | Test boundary values under a named code edition. With no standard selected return raw values only. |

## P2 · Inspection, reporting and performance

### v2.7.x · Visual and spatial inspection

- [x] Render model-coordinate frame projections without changing the current selection or view.
- [x] Expose `get_selection`, `select_objects` and `capture_model_view`. Hidden, minimized and ambiguous windows return an unsupported outcome.
- [ ] Add `zoom_to_objects` and `restore_view` if CSI exposes camera methods. The installed `cView` interfaces only refresh. Scope capture to the intended model viewport. Save prior view and selection per session and restore temporary changes after errors.
- [x] Define point, segment and closest-point semantics for `measure_distance`. Use explicit units and elevation tolerance for `group_by_elevation`. Keep inferred elevation groups distinct from assigned stories.
- [x] Report gross frame quantities by material and section with density sources, offsets, missing weight counts and opening coverage.
- [x] Detect collinear partial overlaps and report net frame length. Weights keep gross totals because overlapping sections can differ.
- [x] Build `export_engineering_report` from the versioned comparison data. Start with HTML, then add Excel and PDF. Include units, model revision, filters, source references, unsupported checks and incomplete coverage.

**Acceptance** - Test two simultaneous sessions, empty selections, hidden windows, cancellation and unsupported transports. Confirm restoration and absence of cross-session changes. Reconcile quantities with a hand-counted fixture and verify identical controls in each export format.

### v2.7.x · Expand supported designs

Prioritize selected ranges, additional codes and multiple bridges. Defer steel batching until staged dependencies have been validated. SAP2000 and ETABS regression checks apply from v2.4.2 onward.

| Product | Next development work | Evidence required |
| --- | --- | --- |
| CSiBridge | Extend the single-bridge, three-request, full-length scope to selected ranges, multiple bridges and additional codes one feature at a time. [Tee ranges, a second bridge and LRFD 2017](verification.md#v300-bridge-scope) are compared. LRFD 2024 is rejected. Box and precast ranges remain open. | Reference comparisons for each new configuration. Unsupported combinations fail before launch. |
| CSiBridge steel | Preserve staged Mdnc and Mdc dependencies when evaluating future batching support. | Staged steel I and U fixtures plus rejection of missing or ambiguous demands. |

### v2.8.x · Workflow suggestions and performance

- [x] [Benchmark bulk table retrieval](verification.md#benchmarks) against repeated COM calls. Add streaming CSV export and measure peak memory. Expose `benchmark_tools` for controlled read-only workloads and record latency percentiles, response bytes, failures and workload size.
- [x] Cache results only when the model revision, analysis identity, product build, units and selection can be verified. Invalidate on edits, reanalysis, reopen and target changes. Bypass caching on uncertain external changes.
- [x] Extend `get_model_context` for a compact `get_model_profile` with counts, units and analysis state. Test compact responses and lazy discovery against the full and restricted inventories. Keep warnings and permission checks visible.
- [x] Build `list_bake_suggestions` and `accept_bake_suggestion` on existing baked tools. Preview repeated sequences, parameters and write effects. Require review before saving. Never persist prior confirmations or execute on acceptance.

**Acceptance** - Compare cold and warm results with uncached controls. Include changed inputs, large exports and a denied write. Publish repeatable benchmark conditions and regression thresholds before applying release gates.

### v3.0 · Cross-product workflows

Demonstrate inspection, analysis, verification and export on a representative model for each product. Document capability differences, supported builds and migration paths. Preserve product-specific engineering semantics and return explicit unsupported outcomes.

## Cross-product checks for every release

| Product | Regression check | Evidence required |
| --- | --- | --- |
| SAP2000 | Check plugin visibility and discovery after hidden shutdown and native restart. | Matching DLL version, visible menu entry and PID-specific in-process attachment. |
| ETABS | Repeat cold reopen and plugin persistence checks on supported builds. | Saved analysis files, lock, units, geometry and reference reactions survive reopening. |
| All three | Separate package checks, offline MCP handshakes and native plugin acceptance in the release matrix. | Record product build, gateway and DLL versions, transport, test date and result. Mark untested combinations explicitly. |

## Release checklist

- [ ] Publish numerical verification coverage and benchmark results per release. Link the product and build matrix to reference fixtures, failed comparisons and untested features. Keep numerical evidence separate from package and connectivity checks.

- [ ] Check MCP tool names, arguments and response fields against the previous release. Test older manifests and exports. Document migrations and reject incompatible schemas with an actionable error.
- [ ] Record preparation, native execution, verification, total time, peak memory and scratch disk use for comparable fixtures. Investigate regressions against the previous measured build.
- [ ] Run the offline [regression suite](../RegressionTests/EngineeringChecks.cs) and [installer checks](../RegressionTests/InstallerChecks.cs). Verify full and restricted tool inventories.
- [ ] Schedule licensed live checks separately on disposable models. Follow the [verification guide](verification.md) for changed workflows.
- [ ] Document measured results, outstanding limitations and migration steps. Clearly label synthetic examples.
- [ ] Verify the commit build, packaged installer, all four binary versions, ZIP checksum and GitHub release attestation.
