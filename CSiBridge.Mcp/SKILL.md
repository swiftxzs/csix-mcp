---
name: csix-cli
description: Drive local CSiBridge, SAP2000, or ETABS sessions from the terminal with zero MCP schema token overhead using csix.exe cli mode.
---

# csix CLI Skill

Use `csix.exe [--product csibridge|sap2000|etabs] cli <tool> '<json>'` to query, audit, build, analyze, and extract results from any supported CSI desktop app.

## Common Commands

```powershell
# List all tools for a product
csix.exe --product csibridge cli list
csix.exe --product sap2000 cli list
csix.exe --product etabs cli list

# Check health, active transport, and optional GitHub release updates
csix.exe cli health '{"check_updates":true}'

# CSiBridge: unified context & preflight
csix.exe cli get_bridge_context
csix.exe cli preflight_check '{"intent":"analysis"}'

# ETABS: story geometry & drifts
csix.exe --product etabs cli stories
csix.exe --product etabs cli summarize_results '{"function":"story_drifts"}'

# SAP2000 / CSiBridge / ETABS: governing envelope & filtered tables
csix.exe cli summarize_results '{"function":"base_react"}'
csix.exe cli modal_summary '{"cases":["Modal"]}'
csix.exe cli get_table '{"table_key":"Bridge Object Definitions 01 - General"}'

# All products: read-only review of an analyzed model, exported as HTML, XLSX, PDF and JSON
csix.exe --product etabs cli review_model '{"cases":["DEAD"]}'

# Large table export. Existing files are never replaced
csix.exe cli get_table '{"table_key":"Joint Coordinates","csv_path":"C:\\temp\\joints.csv"}'

# Safety checkpoints & before/after model diff
csix.exe cli save_checkpoint '{"label":"before-edit"}'
# Snapshot and diff need the same gateway process. Use a batch or a persistent MCP session.
csix.exe cli verify_ledger_integrity
```
