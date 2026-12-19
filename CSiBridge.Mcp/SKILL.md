---
name: csibridge-cli
description: Drive a local CSiBridge 23-27 session from the terminal with zero MCP schema token overhead using CSiBridge.Mcp.exe cli mode (automatically uses the in-process CSiBridge.Plugin Named Pipe when active, or falls back to COM).
---

# CSiBridge CLI Skill

Use `CSiBridge.Mcp.exe cli <tool> '<json>'` to query, audit, build, analyze, and extract results from a local CSiBridge model.

## Common Commands

```powershell
# List all 45 tools
CSiBridge.Mcp.exe cli list

# Check health & active transport (in-process-pipe vs out-of-proc-com)
CSiBridge.Mcp.exe cli health

# Inspect open bridge model (bridge objects, layout lines, deck sections, lanes, design codes)
CSiBridge.Mcp.exe cli bridge_summary

# Audit model health (pending updates, lock state, unanalyzed/failed load cases, counts)
CSiBridge.Mcp.exe cli audit_model

# Save a local .bdb safety checkpoint before edits
CSiBridge.Mcp.exe cli save_checkpoint '{"label":"before-edit"}'

# Search both OAPI + Bridge Modeler CHM docs and inspect exact parameters
CSiBridge.Mcp.exe cli search_api '{"query":"concrete box girder fillet","limit":5}'
CSiBridge.Mcp.exe cli api_doc '{"path":"BridgeModeler_1.BridgeObject.Update"}'

# Read or edit database tables (large tables spill to CSV automatically)
CSiBridge.Mcp.exe cli list_tables '{"contains":"Bridge"}'
CSiBridge.Mcp.exe cli get_table '{"table_key":"Bridge Object Definitions 01 - General"}'

# Run analysis & extract superstructure cut forces
CSiBridge.Mcp.exe cli run_analysis
CSiBridge.Mcp.exe cli get_bridge_super_cut_results '{"bridge_name":"BOBJ1","kind":"forces","cut_index":1}'
```

## Safe Editing Loop
1. `save_checkpoint` before destructive edits.
2. `survey_change_impact` to check dependent bridge objects and load combinations.
3. `set_model_locked '{"locked":false}'` if locked.
4. Apply edits via `call_api` or `edit_table`, then call `update_bridge_object` if Bridge Modeler objects changed.
5. Verify with `audit_model` and save a summary with `report_task_result`.
