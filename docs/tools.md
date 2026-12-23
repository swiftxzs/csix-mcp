# Tool directory

[Back to the README](../README.md) · [Client setup](setup.md)

The development `full` profile includes 78 shared tools. CSiBridge has 107 tools, SAP2000 has 89 and ETABS has 87. The tables below follow the gateway’s `cli list` output. RO and RW are the gateway’s read-only and write-capable classifications. Filtered results and table queries temporarily change CSI selections. The gateway attempts restoration even on errors. Avoid concurrent changes from another client.

Use `cases` or `combos` with `get_results` and `summarize_results` to select output. Omitting both or supplying empty lists preserves the current selection.

Use full Windows paths for `open_model` and `save_model`. Save into an existing folder using the native extension for your product. For example, use `C:\Models\tower.edb` for ETABS. A workflow preview checks the path format and extension without requiring the file to exist.

| Product | Save | Additional formats for opening |
| --- | --- | --- |


## Check a static inventory

In v2.6.0, `check_equilibrium` accepts an optional `expected_ids` object alongside the [existing inventory inputs](verification-data/README.md#input-conventions). Take these IDs from a separate load and reaction register. Copying them from the rows being checked would hide omissions. List every group, including empty groups. Each ID must be unique across groups. Pass `from_model: true` when connected to run a 6-DOF live force and moment balance about CSI's `BaseReact` origin across joint forces/moments, global/projected/gravity/local frame distributed & point loads, area uniform loads, and frame/area self-weight; any unsupported load sources force `residuals_only`.

`compare_models` and `compare_analysis_results` also accept `before_review_path` and `after_review_path` to diff two `review.json` files produced by `review_model` (reporting step outcome changes, model counts, frame takeoff deltas and base reaction deltas).

```json
{
  "expected_ids": {
    "concentrated": [],
    "distributed": ["line"],
    "self_weight": [],
    "other": [],
    "reactions": ["b"]
  }
}
```

Read `assessment` first. Without a register it is `residuals_only`. A discrepancy gives `incomplete` with `missing` and `unexpected` entries by group and ID, even if the residuals are zero. Matching IDs allow a provisional `balanced` or `unbalanced` assessment using component tolerances. The existing `supplied_resultants_balance` flag can still be true without a register and is suppressed for mismatches. Each entry in `contributions` gives its global force and moment about the requested origin. The gateway cannot establish that the register covers the entire CSI model.

## Export bridge diagnostics from a retained job

The v2.5.1 tool `export_bridge_design_diagnostics` is available for CSiBridge in the full, analysis and results profiles. It reads local job evidence without connecting to CSI. Use `list_bridge_design_jobs` in the full or analysis profile to find an ID. For MCP, supply the single argument `job_id`. For PowerShell 7.3 or later, run the following from the build directory.

```powershell
./csix.exe --product csibridge --profile analysis cli list_bridge_design_jobs
$payload = @{ job_id = $jobId } | ConvertTo-Json -Compress
./csix.exe --product csibridge --profile results cli export_bridge_design_diagnostics $payload
```

Replace `$jobId` with the ID of an inactive job. Each invocation creates a new directory under that job and returns the JSON and CSV paths. The tool leaves model files untouched. A failed or cancelled job can contribute its verified prefix, with missing assignments listed in JSON. Active and uncertain jobs, empty prefixes, missing result fingerprints, changed tables and incompatible units are rejected. Older jobs without result hashes need a new run.

The tool response and JSON include `withholding_reasons`. All exports list `unverified_governing_rules` and `unverified_bridge_precision`. Partial runs also list `incomplete_coverage`. Full assignment coverage alone cannot establish equivalence.

**Read the evidence per batch.** Schema 1 keeps the native flexure extrema and associated resistance, service stress extrema and highest flagged shear D/C ratio with concurrent Vu, Mu, Nu and Vr. The tool never divides by resistance. Ties use exact displayed values. Identical repeated service controls share a JSON record with all source pointers. CSV emits one row per source. Text beginning with a spreadsheet formula marker is prefixed with an apostrophe in CSV. Use JSON for the original identifiers.

`Location.Table` and `Sources[].Row` identify the native table and one-based row in the retained `results.json`. File and model paths are relative to the job directory. Model hashes describe the original output and do not imply the BDB still exists after scratch cleanup. Units come from the saved CSI display system. Coverage refers to batch completion only. Every control is provisional and `combined_report` stays false.

## Product-specific tools
| --- | --- | --- | --- |
| CSiBridge | `.bdb` | `.b2k`, `.$br` |
| CSiBridge | `bridge` | [`cleanup_bridge_design_job`](verification.md#bridge-job-recovery) | RW |
| CSiBridge | `bridge` | [`get_bridge_design_job`](verification.md#bridge-job-recovery) | RO |
| CSiBridge | `bridge` | [`list_bridge_design_jobs`](verification.md#bridge-job-recovery) | RO |
| CSiBridge | `bridge` | [`run_bridge_design_batches`](verification.md#batched-superstructure-design) | RW |
| CSiBridge | `bridge` | `audit_bridge_demands` | RO |
| CSiBridge | `bridge` | `bridge_summary` | RO |
| CSiBridge | `bridge` | `cancel_bridge_design_job` | RW |
| CSiBridge | `bridge` | `get_bridge_context` | RO |
| CSiBridge | `bridge` | [`export_bridge_design_diagnostics`](#export-bridge-diagnostics-from-a-retained-job) | RO |
| CSiBridge | `bridge` | `get_bridge_design_diagnostics` | RO |
| CSiBridge | `bridge` | `get_bridge_design_status` | RO |
| CSiBridge | `bridge` | [`get_bridge_envelope`](#read-a-single-bridge-batch) | RO |
| CSiBridge | `bridge` | `resume_bridge_design_job` | RW |
| CSiBridge | `bridge` | `start_bridge_design_job` | RW |
| CSiBridge | `bridge` | `validate_bridge_design` | RO |
| CSiBridge | `core` | `bridge_design_codes` | RW |
| CSiBridge | `core` | `generate_default_bridge_loads` | RW |
| CSiBridge | `core` | `new_bridge_model` | RW |
| CSiBridge | `core` | `update_bridge_object` | RW |
| CSiBridge | `inspection` | `get_bridge_design_results` | RO |
| CSiBridge | `inspection` | `get_bridge_rating_results` | RO |
| CSiBridge | `inspection` | `inspect_construction_stages` | RO |
| CSiBridge | `bridge` | `validate_staged_construction` | RO |
| CSiBridge | `bridge` | `audit_moving_loads` | RO |
| CSiBridge | `bridge` | `audit_prestress` | RO |
| CSiBridge | `inspection` | `inspect_moving_loads` | RO |
| CSiBridge | `inspection` | `inspect_prestress` | RO |
| CSiBridge | `results` | `get_bridge_substructure_results` | RO |
| CSiBridge | `results` | `get_bridge_super_cut_results` | RO |
| ETABS | `.edb` | `.e2k`, `.$et` |
| ETABS | `core` | `stories` | RO |
| ETABS | `inspection` | `audit_story_results` | RO |
| ETABS | `inspection` | `get_diaphragm_assignments` | RO |
| ETABS | `inspection` | `get_mass_rigidity_centers` | RO |
| ETABS | `inspection` | `get_modal_mass_participation` | RO |
| ETABS | `inspection` | `get_pier_spandrel_results` | RO |
| ETABS | `inspection` | `get_story_drifts` | RO |
| ETABS | `inspection` | `get_story_forces` | RO |
| ETABS | `inspection` | `get_story_stiffness` | RO |
| Product | Toolset | Tool | Access |
| SAP2000 | `.sdb` | `.s2k`, `.$2k` |
| SAP2000 | `inspection` | `get_buckling_factors` | RO |
| SAP2000 | `inspection` | `get_time_history_envelope` | RO |
| SAP2000 | `inspection` | `get_pushover_steps` | RO |
| SAP2000 | `inspection` | `inspect_sap_member` | RO |
| SAP2000 | `inspection` | `get_buckling_modes` | RO |
| SAP2000 | `inspection` | `get_cable_assignments` | RO |
| SAP2000 | `inspection` | `get_frame_design_results` | RO |
| SAP2000 | `inspection` | `get_hinge_states` | RO |
| SAP2000 | `inspection` | `get_pushover_curve` | RO |
| SAP2000 | `modeling` | `generate_structure` | RW |
| SAP2000 | `modeling` | `preview_structure` | RO |

For SAP2000, supply `case` for signed factors and add `joint` for pushover or history. History defaults to local `U1` and accepts U1 through U3 or R1 through R3. Each controlling row retains the native time in seconds and tied rows. Pushover pages accept `cursor` and `limit` (up to 200). The caller chooses the joint. The tool does not infer a displacement control point. Both tools temporarily select step output and restore the previous option.

For `inspect_sap_member`, pass `name` and `kind` (frame or cable). Axial behavior describes assigned zero limits only. Use `get_hinge_states` for native result tables separate from frame hinge assignments.

### ETABS story results

`audit_story_results` takes an exact `case` and `direction` (X or Y) with optional `story`, `modal_case`, `standard` (`ASCE7-22` or `EC8`) and `allowable_drift`. Use the analysis or results profile. The case must be finished and the model locked. Read `issues` on the response and each floor. A visible result sets `available` without guaranteeing full coverage. When `standard` or `allowable_drift` is supplied, the response includes a `screening` block with clause references and raw values (screening only, not a code compliance verdict).

Drift and maximum-to-average ratios use the selected direction. Force rows retain both axes, locations and steps. Review VX and MY for X or VY and MX for Y. Table values preserve native display precision and decimal separators. References use one-based source rows under current display filters. Each floor includes at most 20 rows per table. The optional modal preview includes up to 100 rows. Use the individual table tools to page through all rows. Diaphragm IDs are compared across visible assignment and center rows. No stiffness or torsional threshold is assumed.

## Shared tools

`render_frame_view` returns SVG (and an optional MCP PNG image block when `include_image: true`) for 1 to 2,000 exact frame names in `frames`, with optional `story` (ETABS), `group` and `elevation`/`elevation_tolerance` filters. Choose XY, XZ (default) or YZ for `plane`. Dots indicate projected joints. Members may overlap in projection. Views with more than 40 frames use titles instead of visible ID labels. Pass frame IDs in `highlight` to draw them thicker and in orange with labels. Set `include_areas: true` to draw up to 500 area outlines behind frames, `include_supports: true` to draw restraint triangles at supported joints, and optional `overlay` (`deformed`, `M3`, `V2`, `P` or `utilization`) with `case` and `scale` for post-processing diagrams.

`material_takeoff` reports gross frame chords, `by_section` subtotals and missing value counts. `same_endpoints_as` identifies a prior frame using the same joint IDs in either order. Gross totals and weights count overlapping members separately. `overlaps` lists up to 100 collinear pairs that share length, including partial overlaps with different joints. `overlap_excess_length` is the repeated length and `net_frame_length` counts it once. Weights have no overlap deduction because sections can differ. End offsets are informational. Set `inspect_openings` to true to read native area opening flags. All areas remain excluded from frame totals. Weight uses the section material's weight per volume in current display units. Zero or unavailable weight density produces a missing estimate.


| Toolset | Read-only | Write-capable |
| --- | --- | --- |
| `audit` | `compare_models`, `compare_analysis_results`, `audit_model`, `diff_model_state`, `get_change_records`, `get_model_context`, `preflight_check`, `snapshot_model_state`, `survey_change_impact`, `verify_ledger_integrity` | `record_change` |
| `bridge` | `list_load_cases`, `list_load_patterns` | — |
| `checkpoints` | — | `manage_checkpoints`, `save_checkpoint` |
| `core` | `connect`, `disconnect`, `status` | `call_api`, `edit_table`, `new_blank_model`, `open_model`, `run_analysis`, `run_design`, `save_model`, `set_model_locked`, `set_units` |
| `docs` | `api_doc`, `inspect_api`, `list_manuals`, `search_api` | — |
| `inspection` | [`capture_model_view`](#capture-the-application-window), `render_frame_view`, `measure_distance`, `material_takeoff`, `inspect_model_region`, `group_by_elevation`, `get_selection`, `get_model_profile`, `benchmark_tools`, `query_objects`, `get_object_properties`, `audit_structural_model`, `check_connectivity`, `find_duplicate_objects`, `find_unconnected_objects`, `check_restraints`, `check_load_assignments`, `check_load_combinations`, `get_solver_diagnostics`, `get_design_summary` | `select_objects` |
| `meta` | `configuration_doctor`, `get_current_target`, `health`, `list_available_targets`, `switch_target` | `batch_execute` |
| `reports` | [`review_model`](#review-a-model), `export_engineering_report`, `get_report_history`, `report_task_result` | — |
| `results` | `get_force_envelope`, `get_critical_results`, `check_equilibrium`, `get_results`, `modal_summary`, `summarize_results`, `verify_analysis` | — |
| `tables` | `get_table`, `list_tables`, `table_fields` | — |
| `toolbaker` | `list_bake_suggestions`, `list_baked_tools` | `accept_bake_suggestion`, `delete_baked_tool`, `run_baked_tool`, `save_baked_tool` |

## Review a model

`review_model` runs the same read-only stages in CSiBridge, SAP2000 and ETABS, then writes HTML, Excel, PDF and JSON to `%LOCALAPPDATA%\csix\reviews`. It is available in the full, analysis and results profiles.

1. Run analysis separately with `run_analysis` and confirm it. The review never starts analysis or design.
2. Call `review_model` with the finished case names, for example `{"cases":["DEAD"]}`. Omit `cases` to inspect the model only.
3. Optionally add `references` and `units` as described for `verify_analysis`. A failed comparison marks that step as failed.

| Stage | Checks |
| --- | --- |
| Inspect | Model profile, structural audit, gross and net frame quantities |
| Verify | Case completion, base reactions, optional references and solver messages |
| Results | Signed frame force extremes for the named cases |
| Product | CSiBridge demand audit per bridge, ETABS story audit per case and direction, SAP2000 frame design summaries |

Each step reports `ok`, `attention`, `unsupported`, `skipped` or `failed`. An `ok` step had no listed finding. It does not establish adequacy, stability or code compliance. The review stops with an error if the model, units or analysis change while it runs. The PDF font covers ASCII only, so other characters appear as code points such as `\u6A4B`. The other formats keep them.

## Capture the application window

`capture_model_view` saves a PNG of the connected application's own window, including its title and menus. Pass `include_image: true` to also return the PNG as an MCP `image` content block. It uses `PrintWindow` first and falls back to Windows Graphics Capture (`WindowsGraphicsCapture`) for hardware-accelerated DirectX/OpenGL viewports such as ETABS 22.7, never reading desktop screen pixels. Restore the window first. Hidden and minimized sessions return `API_UNSUPPORTED`, as does any case where one window cannot be matched to the connected model. Use `render_frame_view` (with `include_image: true`) for hidden sessions. The CSI API offers refresh methods only, so the gateway cannot zoom to objects or restore a camera.

## Export large tables

Pass `csv_path` to `get_table` to stream a table from the file CSI writes. The gateway holds one row at a time and returns up to 50 preview rows. Check `export_method` in the response.

- `native-stream` means every row matched the header width.
- `array` means the gateway read the table through the array API. This happens with `sort_by`, with one-column tables and when a cell contains a line break.

Both methods produce the same CSV, with field keys as headers and native decimal separators. An existing file is never replaced. CSI does not quote commas in its own CSV output, so calling `GetTableForDisplayCSVFile` directly with a comma separator can shift columns.

## Result reuse

`get_results` can reuse rows, and only in a hidden session that this gateway started, on a locked model it analyzed, for explicit cases of an object, element or the All group. The key covers the model session, revision, file, units, product build and the size and time of the analysis files. Read `cache.status` for `hit`, `miss` or `bypassed` and `cache.reason` for the cause. Attached sessions always read from CSI because a desktop user could change the model. Combinations are also always read because they stay editable on a locked model. Pass `use_cache: false` for an uncached control.

## Benchmark read-only tools

`benchmark_tools` times one permitted read-only tool with fixed inputs, for example `{"tool":"get_results","runs":20,"args":{"function":"FrameForce","cases":["DEAD"],"cursor":0}}`. It reports first and repeat latency, failures, rows, response bytes, cache use and gateway memory. p95 needs 20 successful runs and p99 needs 100. Otherwise they are null. A `csv_path` in `args` is replaced by temporary files that are deleted after each run. Memory excludes the CSI application.

## Inspect the installed API

See the [workflow and permissions guide](engineering.md) for preview, confirmation, verification and recovery. Use `search_api` to find a CSI method and `api_doc` to inspect its parameters before using `call_api`. The gateway reads local help files for the selected product. Use `list_manuals` for the available manual catalog.

To see the exact tool list for a different profile, run `.\csix\csix.exe --product sap2000 --profile analysis cli list` from the extracted folder.

## Validate staged construction

Call `validate_staged_construction` with the exact bridge name, for example `{"name":"BOBJ1"}`. Available in CSiBridge full, analysis, modeling and results profiles. Run after updating the bridge and generating the intended cases. The tool reads the current model without saving or starting analysis.

- **Model-wide** checks cover visible staged cases, consecutive stages starting at 1, durations, base case dependencies, group membership and operation order. An issue in another visible case can affect the result.
- **Bridge-specific** checks include the demand audit and tracing steel Mdnc and Mdc combinations to staged cases and native design actions.
- **Supported operations** include Add Structure, Remove Structure, Load Objects and Load Objects If Added on groups. Load checks cover pattern references and finite nonzero scale factors. Unsupported operations, targets and unresolved initial conditions block a clean result. An empty display table cannot establish coverage.

Review `issues` and `warnings` even when `checks_passed` is true. Operation row numbers refer to the displayed Nonlinear Stage Data table. Use `inspect_construction_stages` to inspect the rows. A passing result covers only the displayed inputs and supported checks. It does not verify load transfer, solver convergence, design adequacy or code compliance.

## Moving load and prestress audits

Run either tool with `{}` after updating the model. Both are model-wide, read-only and available in CSiBridge full, modeling, analysis and results profiles. The response includes current units and model provenance. A status of `checked` covers only the supported inputs. `incomplete` means evidence was unavailable. `issues` indicates findings and can also include unavailable evidence.

### Moving loads

`audit_moving_loads` reads visible LinMoving cases and general vehicle tables using current CSI display filters. Inspect `table_rows` and `assignment_sample` for up to 50 assignment rows with lane and vehicle names. Each reference uses the case and assignment number together. Floating lane names include the parent lane, for example `<LANE1>FLane1`. A zero maximum is accepted for generated assignments. Review filtered or unsupported vehicles in CSI before changing references. Use `inspect_moving_loads` to inspect individual source tables. Vehicle load presence does not establish axle geometry, envelope completeness or code compliance.

### Prestress

`audit_prestress` reads TendonObj geometry, properties and GetLoadForceStress assignments directly. It checks consecutive points, section and pattern references, positive jacking values, jacking metadata presence and finite nonnegative values for curvature, wobble, anchorage, elastic shortening, creep, shrinkage and steel relaxation. Explicit zero and missing values are distinguished. All returned objects are checked. The sample includes up to 30 tendons and five load rows per tendon in native units. The tool does not calculate effective prestress, verify allowable stresses or infer tendon objects from frame section definitions.

## Read a single bridge batch

Use the CSiBridge full, analysis or results profile. Obtain a local job ID from `list_bridge_design_jobs` in full or analysis. Call `get_bridge_envelope` without a CSI connection. Replace the placeholder ID and use an exact native station string.

```json
{"job_id":"<local job ID>","batch":1,"station":"6","side":"Before","field":"DemandMin","limit":20}
```

The batch is one-based and required. Only a verified batch of an inactive completed, failed or cancelled job is eligible. The gateway checks that result file against the manifest, source evidence, assignments, schema and coverage. The job-level coverage flag comes from the manifest. Other result files and current BDB contents are outside the query. For all verified batches use `export_bridge_design_diagnostics`.

Optional filters use exact text for request, station, side, girder, part, point and field. Omit filters to discover native labels. Read `available_fields`, `total` and `controls`. Pass `next_cursor` as `cursor` until absent or null. The page limit is 1 to 100. A page can split ties. A zero match count is not a zero demand.

- DemandMin and DemandMax retain the corresponding signed resistance from the source row. No ratio is inferred.
- StressMin and StressMax retain the stress point and girder part.
- DCRatio uses native flagged shear rows and carries Vu, Mu, Nu and Vr together. Keep the native units and case context.
- Each provisional control includes the demand set, combination, step, distinct tie count, source file, one-based row and retained fingerprints. Never merge these values into a design verdict.

For a connected model, `get_bridge_design_status` and `get_bridge_design_diagnostics` summarize all visible station rows for the named bridge. Each request shows up to ten unsuccessful rows with their original table indices. The raw station preview retains its multi-bridge scope. The diagnostics variant adds demand counts and request-specific issues. Review the full demand audit for model-wide findings.
