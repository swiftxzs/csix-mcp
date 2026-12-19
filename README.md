<p align="center">
  <img src="docs/images/csibridge-mcp-logo.svg" alt="csibridge-mcp" width="150" />
</p>

<h1 align="center">csibridge-mcp</h1>

<p align="center">
  Local Model Context Protocol (MCP) &amp; CLI gateway for Computers and Structures, Inc. <strong>CSiBridge 23–27</strong> (with in-process plugin support, plus SAP2000 &amp; ETABS Python servers).
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/csibridge-mcp/actions/workflows/build.yml"><img src="https://github.com/swiftxzs/csibridge-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="license" /></a>
  <a href="https://github.com/swiftxzs/csibridge-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/swiftxzs/csibridge-mcp" alt="latest release" /></a>
  <img src="https://img.shields.io/badge/CSiBridge-23--27-0B5FFF" alt="CSiBridge 23-27" />
  <img src="https://img.shields.io/badge/.NET-10%20C%23-512BD4" alt=".NET 10 C#" />
  <img src="https://img.shields.io/badge/MCP-49%20tools-6C47FF" alt="MCP 49 tools" />
  <img src="https://img.shields.io/badge/Zero-NuGet%20Deps-10B981" alt="Zero NuGet Deps" />
</p>

> **Unofficial.** This project is not affiliated with, endorsed by, or supported by Computers and Structures, Inc. (CSI). CSiBridge, SAP2000, and ETABS are registered trademarks of CSI. No proprietary CSI DLLs, type libraries, or help files are redistributed.

---

## Overview

`csibridge-mcp` connects MCP-capable AI clients (**Google Antigravity**, **Claude Desktop**, **Claude Code**, **OpenAI Codex**, **Cursor**, and any stdio MCP client) — as well as terminal coding agents via a **zero-token CLI mode** — directly to a local **CSiBridge** session through its native `.NET` / COM API (`CSiBridge1.dll`).

Build and edit parametric bridges (layout lines, deck sections, lanes, vehicles, abutments, bents, tendons, staged construction), run analyses and design checks, query superstructure/substructure cuts and interactive database tables, create local `.bdb` checkpoints, and generate structured engineering reports locally with no cloud relay.

| Aspect | Details |
|---|---|
| **Host application** | CSiBridge 23–27 (Windows x64; tested on **CSiBridge 27**, OAPI `2.015`, 445 reachable interfaces) |
| **Architecture** | `.NET 10` zero-dependency C# MCP/CLI gateway (`CSiBridge.Mcp`) + optional in-process `cPlugin` Named Pipe host (`CSiBridge.Plugin`) with automatic COM fallback |
| **Local transport** | Persistent, Windows-SID-ACL, token-authenticated Named Pipe (`\\.\pipe\csibridge-mcp-<pid>`) when plugin is active, or single-STA out-of-process COM (`CSiBridge1.Helper`) |
| **Tool surface** | **49 typed tools** across 10 toolsets (`--profile minimal\|modeling\|analysis\|results\|full`; `--read-only` exposes 29 read-only tools) + **4 built-in MCP prompts** |
| **Live Activity HUD** | Non-focus-stealing bottom-right Activity Toast window pops up automatically when tools run, shows live status/elapsed time, and auto-hides when idle (`--no-toast` to disable) |
| **Documentation** | Indexes both local CHM help files (`CSI_OAPI_Documentation.chm` + `CSI_OAPI_Bridge_Modeler.chm`, **2,986 functions**) and the `Manuals\BridgeDocs.xml` PDF catalog (**189 manuals**) |
| **Safety controls** | `--read-only`, 5 named profiles, Windows SID ACL Named Pipe, `operation_id` deduplication, formal `CsiErrorCode` taxonomy, `preflight_check`, result provenance, lock/unit guards, local `.bdb` checkpoints, SHA-256 hash-chained change ledger |
| **License** | MIT (adapted from [rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp); gateway & safety patterns inspired by [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp)) |

---

## Capabilities

| Area | What you can do |
|---|---|
| **Parametric Bridge Modeler** | Create parametric bridges (`new_bridge_model`), inspect all layout lines, 14 deck section types, variations, diaphragms, splices, bearings, restrainers, soil profiles, foundation springs, abutments, bents, lanes, vehicles, and update linked spine/area/solid models (`update_bridge_object`). |
| **Loads & Moving Loads** | Inspect load patterns (including `AutoWindBridge`, `AutoSeismic`), load cases (Static, Nonlinear, Staged Construction, Moving Load, Modal, Response Spectrum, Time History, Buckling), and generate default bridge load cases/requests (`generate_default_bridge_loads`). |
| **Analysis & Design** | Run all or selected load cases (`run_analysis`), execute Concrete Frame, Steel Frame, and Concrete Shell design (`run_design`), and read/set active Superstructure, Substructure, Rating, and Seismic bridge design codes (`bridge_design_codes`). |
| **Bridge & Structural Results** | Query superstructure cut locations, forces (`BridgeSuperCutForces`), longitudinal stresses, web principal stresses (`get_bridge_super_cut_results`), substructure bent/column stations (`get_bridge_substructure_results`), and any `Results.*` function (`get_results`) with automatic CSV spillover. |
| **Interactive Database Tables** | List, inspect fields (cached per session), read with case/combo filtering, and merge/replace importable tables (`edit_table`) with lock guards and full import logs. |
| **Safety, Audit & Checkpoints** | Run `audit_model` (pending bridge updates, lock state, unanalyzed/failed cases), `survey_change_impact` before edits, save/restore local `.bdb` checkpoints (`save_checkpoint`, `manage_checkpoints`), and maintain a persistent JSONL change ledger. |
| **Batching, ToolBaker & Reports** | Execute multi-step workflows with optional pre-batch checkpoints (`batch_execute`), save/replay parameterized workflows (`save_baked_tool` / `run_baked_tool`), and save structured Markdown engineering reports (`report_task_result`). |
| **Whole-API Reflection & Docs** | Call any of ~3,000 `cSapModel` functions via `call_api`, search both OAPI + Bridge Modeler CHM help files (`search_api` / `api_doc`), and browse the local PDF manual catalog (`list_manuals`). |

---

## Showcase

<p align="center">
  <img src="docs/images/csibridge-mcp-demo.gif" alt="Live capture of CSiBridge 27 driven by CSiBridge.Mcp v1.3.0 over MCP stdio" width="820" />
</p>

*Live desktop capture of **CSiBridge 27** driven by `CSiBridge.Mcp.exe` v1.3.0 over real MCP `stdio`: `connect` + `health` → `new_bridge_model` (3-span `30m + 42m + 30m` Concrete Box Girder in `kN_m_C`) → `save_model` + `get_bridge_context` → `preflight_check` + `run_analysis` → `get_results` (`modal_periods` / `base_react`) + `report_task_result`.*

Example prompts you can run immediately:

- *"Connect to CSiBridge, run `audit_model` and `bridge_summary`, and flag any bridge objects with pending updates."*
- *"Save a checkpoint `before-girder-edit`, survey change impact on deck section `BSEC1`, unlock the model, update the bridge object, and re-run DEAD + HL93."*
- *"Extract superstructure cut forces and longitudinal stresses for `BOBJ1` at mid-span and interior piers, and save a summary report via `report_task_result`."*
- *"Build a 2-span straight concrete box girder bridge (`30m + 30m`) in `kN_m_C`, generate default bridge load cases, save it, and report the first 5 modal periods."*

---

## Architecture

```text
AI Client (Antigravity / Claude Code / Claude Desktop / Codex / Cursor)
  |  MCP over stdio (strict JSON-RPC on stdout)   OR   Direct CLI + SKILL.md (0 idle tokens)
  v
CSiBridge.Mcp (.NET 10 C# Gateway — zero NuGet deps, single STA COM executor)
  |
  +---> Fast path: Local Named Pipe (\\.\pipe\csibridge-mcp-<pid> + session token)
  |       v
  |     CSiBridge.Plugin (In-process cPluginContract DLL -> UI-thread marshaling)
  |       v
  |     CSiBridge 23–27 live cSapModel (in-process, 10–50x faster)
  |
  +---> Automatic fallback: Out-of-process COM (CSiBridge1.Helper -> GetObject / CreateObjectProgID)
          v
        CSiBridge 23–27 (Windows desktop)
```

- **Zero CSI redistribution**: `CSiBridge.Mcp` loads `CSiBridge1.dll` dynamically from your newest installed `C:\Program Files\Computers and Structures\CSiBridge <N>` (or `CSIBRIDGE_DIR`) at runtime; `CSiBridge.Plugin` references it with `<Private>false</Private>`.
- **Strict `stdio` hygiene**: In MCP stdio mode, `Console.Out` is redirected to `Console.Error` at startup while `McpServer` owns the raw stdout handle — preventing any COM or runtime warning from corrupting JSON-RPC.

---

## Quick Start

### 1. Build from source (requires .NET 10 SDK on Windows)

```powershell
git clone https://github.com/swiftxzs/csibridge-mcp.git
cd csibridge-mcp

# Build the C# MCP & CLI gateway
dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release

# (Optional) Build the in-process CSiBridge plugin for 10-50x faster Named Pipe execution
dotnet build CSiBridge.Plugin\CSiBridge.Plugin.csproj -c Release

# Run headless selftest (validates MCP handshake, COM reflection across 445 interfaces, and dual-CHM index)
.\CSiBridge.Mcp\bin\Release\net10.0-windows\CSiBridge.Mcp.exe --selftest
```

### 2. Optional: Enable the In-Process Plugin (`CSiBridge.Plugin`)
1. Open **CSiBridge** → **Tools → Add/Show Plugins**.
2. Browse to `CSiBridge.Plugin\bin\Release\net10.0-windows\CSiBridge.Plugin.dll` and add it.
3. Launch it once from **Tools → Plugins** — a small status window opens showing `\\.\pipe\csibridge-mcp-<pid>`.
4. `CSiBridge.Mcp` automatically detects the active pipe and switches to `transport: "in-process-pipe"`. If the plugin window is closed, it falls back seamlessly to COM.

---

## Client Configuration

### Google Antigravity (`~/.gemini/config/mcp_config.json` or `.agents/mcp_config.json`)

```json
{
  "mcpServers": {
    "csi-csibridge": {
      "command": "C:\\path\\to\\csibridge-mcp\\CSiBridge.Mcp\\bin\\Release\\net10.0-windows\\CSiBridge.Mcp.exe",
      "args": ["--profile", "minimal", "--tool-timeout-sec", "300"],
      "timeoutSeconds": 600
    }
  }
}
```

### Claude Desktop (`claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "csi-csibridge": {
      "command": "C:\\path\\to\\csibridge-mcp\\CSiBridge.Mcp\\bin\\Release\\net10.0-windows\\CSiBridge.Mcp.exe",
      "args": ["--profile", "minimal"]
    }
  }
}
```
*(Or use the Python `.mcpb` bundle built via `.\build.ps1 CSiBridge`.)*

### OpenAI Codex (`~/.codex/config.toml`)

```toml
[mcp_servers.csi-csibridge]
command = 'C:\path\to\csibridge-mcp\CSiBridge.Mcp\bin\Release\net10.0-windows\CSiBridge.Mcp.exe'
args = ["--profile", "minimal", "--tool-timeout-sec", "300"]
startup_timeout_sec = 30
tool_timeout_sec = 600
```

### Zero-Token CLI Mode (Antigravity, Claude Code, Codex, Cursor)

Skip MCP tool-schema overhead completely by using `CSiBridge.Mcp.exe cli` alongside [`CSiBridge.Mcp/SKILL.md`](CSiBridge.Mcp/SKILL.md):

```powershell
CSiBridge.Mcp.exe cli list
CSiBridge.Mcp.exe cli health
CSiBridge.Mcp.exe cli bridge_summary
CSiBridge.Mcp.exe cli audit_model
CSiBridge.Mcp.exe cli get_table '{"table_key":"Bridge Object Definitions 01 - General"}'
```

---

## Tools

| Toolset | Read-only | Total | Examples |
|---|---:|---:|---|
| `core` | 3 | 12 | `connect`, `disconnect`, `status`, `open_model`, `new_blank_model`, `new_bridge_model`, `save_model`, `set_units`, `set_model_locked`, `run_analysis`, `run_design`, `call_api` |
| `bridge` | 4 | 7 | `get_bridge_context`, `bridge_summary`, `update_bridge_object`, `generate_default_bridge_loads`, `list_load_patterns`, `list_load_cases`, `bridge_design_codes` |
| `tables` | 3 | 4 | `list_tables`, `table_fields` *(cached)*, `get_table` *(CSV spillover + provenance)*, `edit_table` *(lock-guarded)* |
| `results` | 3 | 3 | `get_results`, `get_bridge_super_cut_results`, `get_bridge_substructure_results` *(all include provenance)* |
| `docs` | 3 | 3 | `search_api`, `api_doc`, `list_manuals` |
| `meta` | 4 | 5 | `health`, `list_available_targets`, `switch_target`, `get_current_target`, `batch_execute` |
| `audit` | 6 | 7 | `preflight_check`, `snapshot_model_state`, `diff_model_state`, `audit_model`, `survey_change_impact`, `record_change` *(SHA-256 hash-chained)*, `get_change_records` |
| `checkpoints` | 0 | 2 | `save_checkpoint`, `manage_checkpoints` (`list`, `restore`, `delete`, `prune`) |
| `reports` | 2 | 2 | `report_task_result`, `get_report_history` |
| `toolbaker` | 1 | 4 | `save_baked_tool`, `list_baked_tools`, `run_baked_tool`, `delete_baked_tool` |
| **Total** | **29** | **49** | Plus **4 built-in MCP prompts**: `bridge_model_audit`, `safe_bridge_edit`, `superstructure_results_review`, `staged_construction_check` |

---

## Safety and Permissions

- **Read-only mode**: `--read-only` strips all 20 mutating tools at registration time, exposing only the 25 safe query/audit/results/docs tools.
- **Lean token mode**: `--profile minimal` exposes only the 20 highest-leverage tools (`health`, `connect`, `status`, `bridge_summary`, `run_analysis`, tables, results, `call_api`, `search_api`, `api_doc`).
- **PID & model pinning**: `switch_target` pins a specific `CSiBridge` PID and `.bdb` path; switching requires `rebind=true`.
- **Lock & unit guards**: `edit_table` and `update_bridge_object` refuse to mutate a locked model; `run_analysis`, `get_table`, and `get_results` always surface `present_units`.
- **Attach-only exit protection**: `disconnect(close_app=true)` never closes a CSiBridge window that the gateway did not launch; COM RCWs are released via `Marshal.FinalReleaseComObject` on disconnect/shutdown.
- **Timeouts & response budgets**: `--tool-timeout-sec` (default `300s`) prevents hung COM calls from freezing `stdio`; `--max-response-chars` (default `120000`) spills oversized JSON to a temp file.

---

## Repository Layout

```text
CSiBridge.Mcp/     C# (.NET 10) MCP & CLI gateway (45 tools, 4 prompts, SKILL.md)
CSiBridge.Plugin/  In-process CSiBridge cPluginContract Named Pipe host (10-50x faster)
CSiBridge/         Python uv MCP server + manifest.json for .mcpb packaging
SAP2000/           Upstream Python MCP server for SAP2000 (from rclab-auth/csi-mcp)
ETABS/             Upstream Python MCP server for ETABS (from rclab-auth/csi-mcp)
common/            Shared Python COM layer, multi-CHM indexer, and MCP tools
docs/images/       Logo and animated HL-93 simulation showcase GIF
build.ps1          Builds dist/*.mcpb bundles for Claude Desktop
```

## License and Attribution

MIT License ([LICENSE](LICENSE)).

- Adapted from **[rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp)** by Vassilis K. Papanikolaou (Laboratory of Reinforced Concrete and Masonry Structures, Aristotle University of Thessaloniki).
- Gateway architecture, safety controls, ToolBaker, and documentation structure inspired by **[bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp)**.
