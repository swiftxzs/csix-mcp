---
name: csix-cli
description: Drive local ETABS, SAP2000, or CSiBridge sessions from the terminal with zero MCP schema token overhead using csix.exe cli mode.
---

# csix CLI Skill

Use `csix.exe [--product csibridge|sap2000|etabs|all] [--profile minimal|compact|modeling|analysis|results|advanced|full] cli <tool> '<json>'` to query, audit, build, visualize, analyze, and export reports from any supported CSI desktop app.

## Common Commands

```powershell
# List tools for a product or unified mode (all 127 tools)
csix.exe --product etabs     cli list
csix.exe --product sap2000   cli list
csix.exe --product csibridge cli list
csix.exe --product all       cli list

# Check installation health, active plugins, client timeouts, and optional GitHub release updates
csix.exe cli configuration_doctor
csix.exe cli health '{"check_updates":true}'

# Compact model profile and structural topology/load audit (any product)
csix.exe --product etabs cli get_model_profile
csix.exe --product etabs cli audit_structural_model

# ETABS: story geometry, drifts, and opt-in ASCE 7-22 / EC8 irregularity screening
csix.exe --product etabs cli stories
csix.exe --product etabs cli audit_story_results '{"case":"WIND","direction":"X","standard":"ASCE7-22","allowable_drift":0.020}'

# SAP2000 / CSiBridge / ETABS: 6-DOF live equilibrium, governing envelopes, and modal summary
csix.exe --product sap2000 cli check_equilibrium '{"case":"DEAD"}'
csix.exe cli summarize_results '{"function":"base_react"}'
csix.exe cli modal_summary '{"cases":["Modal"]}'

# Visual inspection: SVG/PNG frame views with overlays (deflection, M3, V2, P, utilization) and live viewport capture
csix.exe --product sap2000 cli render_frame_view '{"plane":"XZ","overlay":"moment","case":"DEAD","include_png":true}'
csix.exe --product etabs   cli capture_model_view '{"include_image":true}'

# CSiBridge: unified context, moving loads, prestress, and staged construction checks
csix.exe cli get_bridge_context
csix.exe cli audit_moving_loads
csix.exe cli audit_prestress
csix.exe cli validate_staged_construction '{"name":"BOBJ1"}'

# All products: read-only review exported as HTML (with SVG), multi-sheet numeric XLSX, PDF, and JSON
csix.exe --product etabs cli review_model '{"cases":["DEAD"]}'

# Compare two saved review.json files across revisions
csix.exe cli compare_analysis_results '{"before_review_path":"C:\\path\\rev1\\review.json","after_review_path":"C:\\path\\rev2\\review.json"}'

# Large table export (streaming CSV; existing files are never overwritten)
csix.exe cli get_table '{"table_key":"Joint Coordinates","csv_path":"C:\\temp\\joints.csv"}'

# Safety checkpoints & tamper-evident ledger verification
csix.exe cli save_checkpoint '{"label":"before-edit"}'
csix.exe cli verify_ledger_integrity
```
