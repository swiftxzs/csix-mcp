<p align="center">
  <img src="docs/images/csibridge-mcp-logo.svg" alt="csix-mcp" width="150" />
</p>

<h1 align="center">csix-mcp</h1>

<p align="center">
  Unified C# (.NET 10) Model Context Protocol (MCP) &amp; CLI gateway for <strong>CSiBridge</strong>, <strong>SAP2000</strong>, and <strong>ETABS</strong> — with in-process plugin support, live Activity Toast HUD, and zero NuGet dependencies.
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml"><img src="https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="license" /></a>
  <a href="https://github.com/swiftxzs/csix-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/swiftxzs/csix-mcp" alt="latest release" /></a>
  <img src="https://img.shields.io/badge/CSI-CSiBridge%20|%20SAP2000%20|%20ETABS-0B5FFF" alt="CSiBridge SAP2000 ETABS" />
  <img src="https://img.shields.io/badge/.NET-10%20C%23-512BD4" alt=".NET 10 C#" />
  <img src="https://img.shields.io/badge/MCP-52%20tools-6C47FF" alt="MCP 52 tools" />
  <img src="https://img.shields.io/badge/Zero-NuGet%20Deps-10B981" alt="Zero NuGet Deps" />
</p>

> **Unofficial.** This project is not affiliated with, endorsed by, or supported by Computers and Structures, Inc. (CSI). CSiBridge, SAP2000, and ETABS are registered trademarks of CSI. No proprietary CSI DLLs, type libraries, or help files are redistributed.

---

## Overview

**`csix`** (`csix-mcp`) connects AI agents (**Google Antigravity**, **Claude Desktop**, **Claude Code**, **OpenAI Codex**, **Cursor**, and any stdio MCP client) — plus terminal coding agents via a **zero-token CLI mode** — directly to local **CSiBridge**, **SAP2000**, and **ETABS** sessions through their native `.NET` / COM OAPI (`CSiBridge1.dll`, `SAP2000v1.dll`, `ETABSv1.dll`).

| Aspect | Details |
|---|---|
| **Supported CSI apps** | **CSiBridge 23–27** *(tested v27, OAPI `2.015`, 445 interfaces, 2,986 CHM docs)* · **SAP2000 23–27** *(tested v27, OAPI `2.015`, 159 interfaces, 2,063 CHM docs)* · **ETABS 18–23** *(tested v22, OAPI `2.01`, 112 interfaces, 1,281 CHM docs)* |
| **Architecture** | Single `.NET 10` C# binary (`csix.exe`, zero NuGet deps) + optional in-process `cPluginContract` Named Pipe host (`CSiBridge.Plugin.dll`) with automatic COM fallback |
| **Local transport** | Persistent, Windows-SID-ACL, token-authenticated Named Pipe (`\\.\pipe\csibridge-mcp-<pid>`) when plugin is active, or single-STA out-of-process COM |
| **Tool surface** | **52 tools** (CSiBridge) · **44 tools** (SAP2000) · **45 tools** (ETABS) across 10 toolsets + **4 built-in MCP prompts** |
| **Live HUD & Updates** | Non-focus-stealing bottom-right **Activity Toast** window (`--no-toast` to disable) + read-only GitHub Release **update notifier** (`health(check_updates=true)`) |
| **Safety controls** | `--read-only`, 5 named profiles (`minimal`, `modeling`, `analysis`, `results`, `full`), PID/model pinning, `preflight_check`, `snapshot_model_state` / `diff_model_state`, `operation_id` dedup, formal `CsiErrorCode` taxonomy, destructive `call_api` guardrails, local checkpoints, SHA-256 hash-chained change ledger (`verify_ledger_integrity`) |
| **License** | MIT |

---

## Showcase

<p align="center">
  <img src="docs/images/csibridge-mcp-demo.gif" alt="Live desktop capture of CSiBridge 27 driven by csix-mcp over MCP stdio" width="820" />
</p>

*Live desktop capture of **CSiBridge 27** driven by `csix` over real MCP `stdio`: `connect` + `health` → `new_bridge_model` (3-span `30m + 42m + 30m` Concrete Box Girder in `kN_m_C`) → `save_model` + `get_bridge_context` → `preflight_check` + `run_analysis` → `get_results` (`modal_periods` / `base_react`) + `report_task_result`.*

Example prompts:
- *"Connect to CSiBridge, run `preflight_check` and `get_bridge_context`, and flag any bridge objects with pending updates."*
- *"Snapshot the model state, save a checkpoint, unlock the model, update deck section `BSEC1`, run `diff_model_state`, and re-run DEAD + HL93."*
- *"Attach to ETABS, call `stories` and `summarize_results(function='story_drifts')`, and save a Markdown report via `report_task_result`."*
- *"Attach to SAP2000, run `concrete` design, and filter the governing beam reinforcement table sorted descending."*

---

## Architecture

```text
AI Client (Antigravity / Claude Code / Claude Desktop / Codex / Cursor)
  |  MCP over stdio (strict JSON-RPC on stdout)   OR   Direct CLI + SKILL.md (0 idle tokens)
  v
csix.exe (.NET 10 C# Gateway — zero NuGet deps, single STA COM executor, Activity Toast HUD)
  |  --product csibridge | sap2000 | etabs
  |
  +---> Fast path (CSiBridge): Persistent Windows-SID-ACL Named Pipe + session token
  |       v
  |     CSiBridge.Plugin.dll (In-process cPluginContract -> UI-thread marshaling)
  |
  +---> Universal path (CSiBridge / SAP2000 / ETABS): Out-of-process COM (cHelper)
          v
        CSiBridge 23–27  |  SAP2000 23–27  |  ETABS 18–23
```

---

## Quick Start

### Option 1: Download Prebuilt Release ZIP
Download `csix-vX.Y.Z-win-x64.zip` from **[GitHub Releases](https://github.com/swiftxzs/csix-mcp/releases/latest)**, extract it, and run the installer:

```powershell
# Preview client config changes first
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf -Client antigravity,claude,codex -Product csibridge

# Install for CSiBridge, SAP2000, or ETABS
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client antigravity,claude -Product csibridge
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client antigravity -Product sap2000
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client antigravity -Product etabs
```

### Option 2: Build from Source (.NET 10 SDK on Windows)

```powershell
git clone https://github.com/swiftxzs/csix-mcp.git
cd csix-mcp

dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release
dotnet build CSiBridge.Plugin\CSiBridge.Plugin.csproj -c Release
dotnet run --project RegressionTests -c Release

# Verify any installed CSI product (headless MCP handshake + COM reflection + CHM index)
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product csibridge --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product sap2000   --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product etabs     --selftest
```

### Live solver regression tests

Run these only on Windows with the matching CSI products installed and licensed. Each command launches a new hidden application through MCP, creates a temporary 3 m cantilever, saves and reopens it, and runs two static analyses. The second run unlocks the model and replaces the load. The test checks the base force and moment, repeat queries without filters, and the force envelope. It requests shutdown of its own instance and removes the temporary model after disconnection.

```powershell
dotnet run --project RegressionTests -c Release -- --live csibridge
dotnet run --project RegressionTests -c Release -- --live sap2000
dotnet run --project RegressionTests -c Release -- --live etabs
```

For `get_results` and `summarize_results`, pass `cases` or `combos` to set the output selection. Omitting both or supplying empty lists preserves the current CSI selection.

The advanced suite applies a horizontal force and axial compression, runs a P-delta case, extracts eigenmodes and runs a uniform response spectrum. ETABS uses a one-story grid and a mass source that includes additional point masses. Run these from the repository root.

```powershell
dotnet run --project RegressionTests -c Release -- --advanced csibridge
dotnet run --project RegressionTests -c Release -- --advanced sap2000
dotnet run --project RegressionTests -c Release -- --advanced etabs
dotnet run --project RegressionTests -c Release -- --bridge csibridge
dotnet run --project RegressionTests -c Release -- --design csibridge
dotnet run --project RegressionTests -c Release -- --design-full csibridge
dotnet build PluginTests -c Release
dotnet run --project RegressionTests -c Release -- --plugin csibridge
```

The bridge suite builds a 24 m concrete box girder, generates default requests, solves the model, and checks a moving-load cut envelope. The design suites then close the model and use CSiBridge's documented `/B P /C` switches to run superstructure design and exit. They reopen the model and check request completion and result tables. `--design` isolates service stress on the temporary model. `--design-full` keeps the strength requests and allows 30 minutes. These checks verify execution and data retrieval, not design adequacy.

The plugin integration test calls the real plugin entry point in a separate .NET 8 Windows Forms host. It passes a live CSiBridge model to the plugin and runs the static test over its named pipe. Test menu registration and native loading separately using the steps below.

When you specify `cases` in `run_analysis`, check `requested_cases_finished` before reading results. CSI can return success even if a case never starts. `incomplete_requested_cases` lists any missing or unfinished cases, including when you use compact output.

After solving a modal case, call `modal_summary` with `{"cases":["Modal"]}` using your case name. Each row gives the mode count, first period in seconds, first frequency in Hz and final cumulative translational mass ratios as fractions. The tool uses `Results.ModalParticipatingMassRatios` from the installed CSI API help. Check the model mass source and restraints if the solver reports no free mass.

### Timeouts and safe retries

- `--tool-timeout-sec` defaults to 300 seconds for MCP and CLI tools. Zero disables the tool deadline. Each CHM extraction also has a 120-second limit.
- Expired queued work is skipped. The gateway requests cancellation of active Windows COM calls and disconnects stalled pipes. CSI may finish a request it already received. Check the model before retrying a timed-out change.
- For a mutating MCP `tools/call`, supply a unique string `operation_id` in `arguments`. Reuse it only for the same request. Concurrent duplicates return `DUPLICATE_OPERATION`. The server remembers the last 500 completed outcomes, including errors, per process. A restart clears this history. Batch steps share the outer deadline. Use the ID on the outer call.
- Recent ledger queries read backward from the end of the JSONL file. Integrity verification still scans the complete file.

### Optional: Enable the In-Process CSiBridge Plugin
1. Build the plugin against the installed CSiBridge API. For CSiBridge 27 the plugin targets .NET 8, while the gateway runs on .NET 10.
2. In **CSiBridge**, open **Advanced → Tools → Add/Show Plug Ins** and add `CSiBridge.Plugin\bin\Release\net8.0-windows\CSiBridge.Plugin.dll`.
3. Launch the plugin from **Advanced → Tools**. Check that the gateway reports `transport: "in-process-pipe"` after attaching. SAP2000 and ETABS use COM.

For a native smoke test, use a new, empty CSiBridge session. Pass the PID from the MCP Host window to `connect` in attach mode and verify both PID and transport before editing. In a temporary kN-m model, fix the base of a 3 m vertical frame and apply 10 kN along global X at the top. Save and solve the case. Check `get_results` with `function="base_react"` for FX of −10 kN and ParamMy of −30 kN·m. Disconnect and close the host window to verify the plugin completion callback.

---

## Client Configuration

### Google Antigravity (`~/.gemini/config/mcp_config.json`)
```json
{
  "mcpServers": {
    "csix-csibridge": {
      "command": "C:\\path\\to\\csix\\csix.exe",
      "args": ["--product", "csibridge", "--profile", "minimal", "--tool-timeout-sec", "300"],
      "timeoutSeconds": 600
    }
  }
}
```

### Claude Desktop (`claude_desktop_config.json`)
```json
{
  "mcpServers": {
    "csix-csibridge": {
      "command": "C:\\path\\to\\csix\\csix.exe",
      "args": ["--product", "csibridge", "--profile", "minimal"]
    }
  }
}
```

### OpenAI Codex (`~/.codex/config.toml`)
```toml
[mcp_servers.csix-csibridge]
command = 'C:\path\to\csix\csix.exe'
args = ["--product", "csibridge", "--profile", "minimal", "--tool-timeout-sec", "300"]
startup_timeout_sec = 30
tool_timeout_sec = 600
```

### Zero-Token CLI Mode (Antigravity, Claude Code, Codex, Cursor)
Use [`CSiBridge.Mcp/SKILL.md`](CSiBridge.Mcp/SKILL.md) with direct CLI commands (zero idle MCP schema tokens):

```powershell
csix.exe --product csibridge cli get_bridge_context
csix.exe --product etabs     cli stories
csix.exe --product sap2000   cli summarize_results '{"function":"base_react"}'
csix.exe --benchmark
```

---

## Tools by Toolset

| Toolset | Read-only | Total (CSiBridge) | Highlights |
|---|---:|---:|---|
| `core` | 3 | 12 | `connect`, `disconnect`, `status`, `open_model`, `new_blank_model`, `new_bridge_model` *(CSiBridge)*, `stories` *(ETABS)*, `save_model`, `set_units`, `set_model_locked`, `run_analysis`, `run_design`, `call_api` *(destructive-guarded)* |
| `bridge` | 4 | 7 | `get_bridge_context`, `bridge_summary`, `update_bridge_object`, `generate_default_bridge_loads`, `list_load_patterns`, `list_load_cases`, `bridge_design_codes` |
| `tables` | 3 | 4 | `list_tables`, `table_fields` *(cached)*, `get_table` *(filter/sort/cursor/CSV + provenance)*, `edit_table` *(lock-guarded)* |
| `results` | 5 | 5 | `get_results`, `modal_summary`, `summarize_results` *(governing min/max/abs_max envelope)*, `get_bridge_super_cut_results`, `get_bridge_substructure_results` |
| `docs` | 3 | 3 | `search_api`, `api_doc`, `list_manuals` |
| `meta` | 4 | 5 | `health` *(with `check_updates`)*, `list_available_targets` *(all CSI apps)*, `switch_target`, `get_current_target`, `batch_execute` |
| `audit` | 7 | 8 | `preflight_check`, `snapshot_model_state`, `diff_model_state`, `audit_model`, `survey_change_impact`, `record_change`, `get_change_records`, `verify_ledger_integrity` |
| `checkpoints` | 0 | 2 | `save_checkpoint`, `manage_checkpoints` (`list`, `restore`, `delete`, `prune`) |
| `reports` | 2 | 2 | `report_task_result`, `get_report_history` |
| `toolbaker` | 1 | 4 | `save_baked_tool`, `list_baked_tools`, `run_baked_tool`, `delete_baked_tool` |
| **Total** | **32** | **52** | CSiBridge: **52** · SAP2000: **44** · ETABS: **45** + **4 built-in MCP prompts** |

---

## Repository Layout

```text
CSiBridge.Mcp/     Unified C# (.NET 10) csix.exe MCP & CLI gateway + SKILL.md
CSiBridge.Plugin/  In-process CSiBridge cPluginContract Named Pipe host
RegressionTests/   Headless checks and opt-in live model tests
PluginTests/       Windows Forms host for the CSiBridge plugin test
docs/images/       csix-mcp logo & live CSiBridge 27 desktop capture showcase GIF
install.ps1        One-command installer for Antigravity, Claude Desktop & Codex
release.ps1        Packages csix-v<ver>-win-x64.zip + SHA256 & publishes GitHub Releases
.github/workflows/ Automated Windows .NET 10 build & headless MCP selftest CI
```

## License and Attribution

MIT License ([LICENSE](LICENSE)).

- Adapted from **[rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp)** by Vassilis K. Papanikolaou (AUTh).
- Gateway architecture, Activity Toast HUD, safety controls, ToolBaker, and README structure inspired by **[bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp)**.
