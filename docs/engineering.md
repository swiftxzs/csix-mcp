# Engineering workflows in v2.4.0

[README](../README.md) · [Tool directory](tools.md) · [Guide audit](guide-audit.md)

## Changes in this release

The [follow-up audit](guide-audit.md#follow-up-audit) describes changes since the v2.3.0 ZIP. A failed preflight blocks the rest of a workflow. An error before a write also stops the workflow, even with `stop_on_error:false`. Review `results`, `steps_skipped` and the current model before retrying. After a failed target switch, verify the PID and path again with `switch_target`. Use `rebind:true` only for an intentional target change.

For explicit analysis cases the gateway reads back the run flags before proceeding. A mismatch stops execution. Inspect the flags before a retry because the application may have applied part of the change. Successful reference checks include `comparisons` with actual, expected, absolute error and tolerance values. A case with multiple output steps requires separate engineering review.

## Start with inspection

In a persistent MCP session, attach by PID and check `status`. Read `get_model_context` for counts or request `{"detail":"full"}` for names. Treat entries in `unavailable` as unknown. Use `preflight_check` with `intent` set to `edit`, `analysis` or `results`. It cannot certify loads, connectivity, code compliance or solver warnings.

For a method you have never used, start with `search_api` and `api_doc`. Inspect the installed signature and test argument binding without starting the application.

```powershell
.\csix\csix.exe --product sap2000 cli inspect_api '{"path":"FrameObj.GetPoints","args":{"Name":"F1"}}'
```

Binding checks types and argument names. It cannot tell whether F1 exists. The classification `Managed` blocks generic access, including unclassified APIs. Use the dedicated tool if available. A method in a newer API may need a registry review. Match the gateway and plugin versions.

## Plan and verify an edit

With `full` enabled, send the following arguments to `batch_execute`. The preview resolves tool names, permissions and schemas without calling CSI. Substitute your actual units, path, revision and project expectations before executing. The preview cannot check dynamic state.

```json
{
  "plan_only": true,
  "steps": [
    {"tool": "snapshot_model_state"},
    {"tool": "set_units", "args": {
      "units": "kN_m_C",
      "expected_units": "kip_ft_F",
      "expected_model": "C:\\Models\\Example.sdb",
      "expected_revision": 2,
      "expect_after": {"present_units": "kN_m_C"}
    }},
    {"tool": "diff_model_state"}
  ]
}
```

After review, set `plan_only` to false and assign one unique `operation_id` on the outer request. Use a new ID for changed arguments. A batch has up to 100 steps. Failed writes stop execution and return partial results. Review earlier steps before recovery. For bulk tables and results, group `get_table` or `get_results` steps with `stop_on_error:false`. Pass `cursor:0` and `max_rows` from 1 to 10,000 for pages. Continue until `next_cursor` is null. Each page re-reads CSI. Keep filters, selection and model unchanged. Omitting the cursor preserves CSV overflow behavior. Explicit CSV paths must be unused and end in `.csv`.

Save parameterized steps with `save_baked_tool`, declare each parameter and use `{{parameter}}` in values. New recipes record their product and schema version. Review legacy recipes before reuse. Send `name`, `params` and `plan_only:true` to `run_baked_tool` first. A one-based `start_step` may skip only read-level steps. Reads can affect output selection and session state. Keep any prerequisites in the resumed portion.

## Permissions and recovery

Set `--max-risk N` in the host configuration. The default is 5. A tool request cannot raise this ceiling. Profiles and `--read-only` can narrow access further. Confirmations are caller acknowledgments. Use client approval controls when a person must authorize each action.

| Level | Examples | Additional checks |
| --- | --- | --- |
| 0 | Local API documentation and signatures | No model access |
| 1 | Attach, inspect, read results | Inspection may select output or write reports and CSV |
| 2 | Start an app, change units, edit, save, run a batch | Each nested step checks its own permissions |
| 3 | Analyze and design | `confirm_execution:true` and a saved model |
| 4 | Unlock, replace table rows, delete, clear | `confirm_destructive:true` |
| 5 | Open, replace, restore or close a model | Also pass `confirm_model` with the active path |

For a fresh model without a path, `UNSAVED` is accepted for new/open only when point, frame and area counts are all zero. This does not detect every unsaved definition. Save meaningful work first. Close is limited to an app this gateway started.

For ordinary geometry and definition writes to a saved model, the gateway copies the on-disk file. That copy excludes unsaved changes. For destructive model operations and explicit `checkpoint_before:true`, the gateway also saves the active model and checkpoints it. **This writes the current file.** Use a working copy. Save new models before important edits. Local recipe and checkpoint deletions have no undo. Restore opens the checkpoint directly. Check the resulting path and use a new Save As path to keep the original.

Core edits can require `expected_model`, `expected_units` and `expected_revision`. Use `expect_after` to assert observed fields such as `PointObj`, `FrameObj`, `AreaObj`, `present_units` or `model_locked`. Names and counts cannot verify member geometry, connectivity or assignments. Check those with dedicated queries or tables. An `observed` record means the gateway completed its read-back. It does not certify design adequacy.

The gateway records session, operation, request digest, state, checkpoint and outcome in its local change ledger. Keep the ledger private. The last 500 operation outcomes are cached in one process. A new CLI invocation is a fresh process. Across restarts or multiple clients, inspect the ledger and the model before repeating work. A timeout can leave a remote call running. `health` with `{"detail":"summary"}` bypasses the STA queue. Check the application before reconnecting.

## Verify a result

After approved `run_analysis` execution, check `verify_analysis` with the intended cases. For a single static row per case, you can supply independent targets. The example assumes a downward 80 kN point load with no other vertical loads and a positive upward reaction.

```json
{
  "cases": ["P"],
  "units": "kN_m_C",
  "references": [{"case": "P", "column": "FZ", "expected": 80, "tolerance": 0.01}],
  "detail": "full"
}
```

Use absolute tolerances from your project. Verification checks case completion, base reaction availability, dimensions and finite values. Temporary result selections are restored. If supplied, `relative_tolerance` is a fraction. The allowed error is the larger of `tolerance` and `abs(expected) × relative_tolerance`. For multi-step or dynamic cases, review individual rows and governing steps before comparing forces. Inspect the CSI analysis log and design output separately. Gateway revisions track changes observed in this process. External edits may be invisible. A null analysis revision means the gateway cannot establish freshness.

## Bridge design readiness

Use `audit_bridge_demands` or `validate_bridge_design` in the CSiBridge modeling, analysis, results or full profile. Pass `{"name":"BOBJ1"}` with the actual bridge object name. Both tools read CSI tables for the selected spans, superstructure requests and demand sets. Review `composite_candidates`, `requests`, `demand_sets`, `combination_cases` and `issues` together.

The audit checks assigned cases, combination members and factors. It flags zero or unreadable factors, circular references and nesting beyond 64 levels. The steel I and U composite checks expect Mdnc and Mdc assignments and a staged case under Mdnc. Precast I requests use numbered sets. The validator also checks pending updates, model lock, known revision changes, enabled requests and completion of referenced cases. Put it before dependent writes in a workflow. Only the validator stops execution on `can_proceed: false`.

These checks rely on CSiBridge 27.1 table names and field values. Inspect the original tables if a different version, language or custom request uses other conventions. A valid reference does not establish that factors, stage order, load combinations or capacity meet a design code. Review CSI design status messages separately.

## Structural inspection

Available in full, modeling, analysis and results profiles. Check the active path, model revision and units first. Use a persistent session and avoid editing during a scan.

1. Use `query_objects` with `{"kind":"frame","limit":100,"cursor":0}`. Optional filters are `names`, `section`, `material`, `group`, `story` (ETABS) and `bounds` (six numbers, minimum XYZ then maximum XYZ). Bounds match any defining joint inside the box. The cursor advances over source objects, so continue until `next_cursor` is null even after an empty page.
2. Use `get_object_properties` with `{"kind":"frame","name":"1"}`, substituting a returned name. Points, frames and areas have different available fields. Materials refer to the section definition.
3. Run `audit_structural_model` with `{"tolerance":0.001,"limit":50}` only if 0.001 is an appropriate coincidence distance in current length units. The tolerance defaults to 0.000001. The limit caps examples, not the scan. Large models may need a longer timeout.
4. Follow up with `check_connectivity`, `find_unconnected_objects`, `find_duplicate_objects` or `check_restraints`. Coincidence is a candidate match to a prior joint. Duplicate frames share endpoints in either order. Duplicate areas share the same joint set. Incidence excludes springs, links, constraints, offsets and solver meshing. Local restraint flags cannot prove stability. Never automatically merge or delete flagged objects.
5. `check_load_assignments` covers joint forces and frame point and distributed loads. Patterns without those assignments can still carry other loads. `check_load_combinations` checks all response combinations, including unused ones. The 27.1 steel fixture included an empty `FatIGroup1`. Inspect affected design requests separately.
6. After analysis, use `get_solver_diagnostics` for case statuses and CSI message samples. `run_analysis` and `verify_analysis` include a bounded message screen. Inspect all original rows, particularly with localized messages, missing tables or truncated results. `get_design_summary` reports available status and summary tables and maximum recognized ratio fields. It does not start design or determine adequacy.

CSV exports stream rows to a new file. Text beginning with spreadsheet formula characters receives a leading apostrophe, except finite numeric values. Use paged JSON for exact source strings. Sorting accepts decimal points or commas without grouping separators.
