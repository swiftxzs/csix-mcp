# csix — Product Context

## Purpose
**csix** (`etabs-sap2000-csibridge-mcp`) is an open-source, local Windows **MCP server and CLI gateway** connecting AI assistants (Claude Code, Codex, Claude Desktop, Antigravity, Cursor) directly to licensed **ETABS**, **SAP2000**, and **CSiBridge** models via the official CSI OAPI.

## Surface Mode
**Operate** — structural engineers use csix to inspect geometry, audit code drift/torsion, check 6-DOF live equilibrium, render force/deformed diagrams, capture GPU viewports, and export verified HTML/Excel/PDF/JSON engineering reports safely on local Windows workstations.

## Platform
`windows-native` (C# .NET 10 single-file MCP/CLI gateway + optional .NET 8 in-process CSI WinForms plugins with tray HUD & live progress toast).

## Users
1. **Structural Engineer (ETABS / SAP2000 / CSiBridge)** — queries open analyzed models safely in read-only or confirmation-gated modes, runs 6-DOF equilibrium checks, compares revisions, and exports traceable engineering reports.
2. **Engineering Automation Developer** — runs headless self-tests, PowerShell CLI workflows, batched CSiBridge concrete design jobs, and structured `review.json` regression checks.

## Commitments
- Honest separation between checked OAPI evidence and engineering judgment.
- Explicit `confirm_execution` / `confirm_destructive` gates, PID/model-path pinning, local checkpoints, and hash-chained JSONL change ledgers.
- Never redistributes proprietary CSI libraries or help files.
