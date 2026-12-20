# Tool directory

[Back to the README](../README.md) · [Client setup](setup.md)

The v2.4.4 `full` profile includes 59 shared tools. CSiBridge adds fourteen bridge tools and ETABS adds `stories`. The tables below follow the gateway’s `cli list` output. RO and RW are the gateway’s read-only and write-capable classifications. Filtered results and table queries temporarily change CSI selections. The gateway attempts restoration even on errors. Avoid concurrent changes from another client.

Use `cases` or `combos` with `get_results` and `summarize_results` to select output. Omitting both or supplying empty lists preserves the current selection.

Use full Windows paths for `open_model` and `save_model`. Save into an existing folder using the native extension for your product. For example, use `C:\Models\tower.edb` for ETABS. A workflow preview checks the path format and extension without requiring the file to exist.

| Product | Save | Additional formats for opening |
| --- | --- | --- |
| CSiBridge | `.bdb` | `.b2k`, `.$br` |
| SAP2000 | `.sdb` | `.s2k`, `.$2k` |
| ETABS | `.edb` | `.e2k`, `.$et` |

## Product-specific tools

| Product | Toolset | Tool | Access |
| --- | --- | --- | --- |
| CSiBridge | `bridge` | `audit_bridge_demands` | RO |
| CSiBridge | `bridge` | `bridge_summary` | RO |
| CSiBridge | `bridge` | `validate_bridge_design` | RO |
| CSiBridge | `bridge` | [`list_bridge_design_jobs`](verification.md#bridge-job-recovery) | RO |
| CSiBridge | `bridge` | [`get_bridge_design_job`](verification.md#bridge-job-recovery) | RO |
| CSiBridge | `bridge` | [`cleanup_bridge_design_job`](verification.md#bridge-job-recovery) | RW |
| CSiBridge | `bridge` | [`run_bridge_design_batches`](verification.md#batched-superstructure-design) | RW |
| CSiBridge | `bridge` | `get_bridge_context` | RO |
| CSiBridge | `core` | `bridge_design_codes` | RW |
| CSiBridge | `core` | `generate_default_bridge_loads` | RW |
| CSiBridge | `core` | `new_bridge_model` | RW |
| CSiBridge | `core` | `update_bridge_object` | RW |
| CSiBridge | `results` | `get_bridge_substructure_results` | RO |
| CSiBridge | `results` | `get_bridge_super_cut_results` | RO |
| ETABS | `core` | `stories` | RO |

## Shared tools

| Toolset | Read-only | Write-capable |
| --- | --- | --- |
| `audit` | `audit_model`, `diff_model_state`, `get_change_records`, `get_model_context`, `preflight_check`, `snapshot_model_state`, `survey_change_impact`, `verify_ledger_integrity` | `record_change` |
| `bridge` | `list_load_cases`, `list_load_patterns` | — |
| `checkpoints` | — | `manage_checkpoints`, `save_checkpoint` |
| `core` | `connect`, `disconnect`, `status` | `call_api`, `edit_table`, `new_blank_model`, `open_model`, `run_analysis`, `run_design`, `save_model`, `set_model_locked`, `set_units` |
| `docs` | `api_doc`, `inspect_api`, `list_manuals`, `search_api` | — |
| `inspection` | `query_objects`, `get_object_properties`, `audit_structural_model`, `check_connectivity`, `find_duplicate_objects`, `find_unconnected_objects`, `check_restraints`, `check_load_assignments`, `check_load_combinations`, `get_solver_diagnostics`, `get_design_summary` | — |
| `meta` | `configuration_doctor`, `get_current_target`, `health`, `list_available_targets`, `switch_target` | `batch_execute` |
| `reports` | `get_report_history`, `report_task_result` | — |
| `results` | `get_results`, `modal_summary`, `summarize_results`, `verify_analysis` | — |
| `tables` | `get_table`, `list_tables`, `table_fields` | — |
| `toolbaker` | `list_baked_tools` | `delete_baked_tool`, `run_baked_tool`, `save_baked_tool` |

## Inspect the installed API

See the [workflow and permissions guide](engineering.md) for preview, confirmation, verification and recovery. Use `search_api` to find a CSI method and `api_doc` to inspect its parameters before using `call_api`. The gateway reads local help files for the selected product. Use `list_manuals` for the available manual catalog.

To see the exact tool list for a different profile, run `.\csix\csix.exe --product sap2000 --profile analysis cli list` from the extracted folder.
