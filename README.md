<p align="center">
  <img src="docs/images/csix-mark.svg" width="112" height="112" alt="csix — ETABS, SAP2000, and CSiBridge MCP server" />
</p>

<h1 align="center">csix — MCP Server &amp; CLI for ETABS, SAP2000, and CSiBridge</h1>

<p align="center">
  <strong>Connect Claude Code, Claude Desktop, Codex, Cursor, VS Code, and AI agents directly to CSI structural models via the official CSI OAPI.</strong><br/>
  Inspect geometry, audit models, run analysis, check 6-DOF equilibrium, render force &amp; deformed diagrams, and export verified engineering reports on Windows.
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/swiftxzs/etabs-sap2000-csibridge-mcp?color=007d8c" /></a>
  <a href="https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases"><img alt="Total downloads" src="https://img.shields.io/github/downloads/swiftxzs/etabs-sap2000-csibridge-mcp/total?color=0f766e" /></a>
  <a href="https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/actions/workflows/build.yml"><img alt="Build and verification" src="https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/actions/workflows/build.yml/badge.svg" /></a>
  <a href="#technical-specifications"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-1674ca" /></a>
  <a href="#architecture"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-6744b2" /></a>
  <a href="docs/tools.md"><img alt="127 unified MCP tools" src="https://img.shields.io/badge/MCP-127%20tools%20%7C%2011%20toolsets-087e82" /></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-365469" /></a>
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/latest"><strong>Download for Windows</strong></a> &nbsp;·&nbsp;
  <a href="#get-started">Get started</a> &nbsp;·&nbsp;
  <a href="#what-you-can-do">Features</a> &nbsp;·&nbsp;
  <a href="#showcase">Showcase</a> &nbsp;·&nbsp;
  <a href="#technical-specifications">Specs</a> &nbsp;·&nbsp;
  <a href="docs/tools.md">Tools</a> &nbsp;·&nbsp;
  <a href="#documentation">Docs</a>
</p>

<p align="center">
  <img src="docs/images/csix-demo.gif" alt="Animated engineering blueprint of csix: moving load and M3 bending moment envelope in CSiBridge, first-mode harmonic sway in SAP2000, and story-level drift audit in ETABS" />
</p>

**csix** (`etabs-sap2000-csibridge-mcp`) is an open-source, local **Model Context Protocol (MCP) server and command-line gateway** for **Computers and Structures, Inc. (CSI)** structural engineering software on Windows: **ETABS**, **SAP2000**, and **CSiBridge**. Built in C# (.NET 10) with optional in-process .NET 8 CSI plugins, it lets AI assistants safely query, build, edit, analyze, verify, and report on real structural models while your licensed CSI desktop software performs every calculation.

> [!TIP]
> **New to MCP or testing on production models?** Start with [`-ReadOnly`](#get-started) or the low-token `compact` profile (18 tools). You can verify the setup with `--selftest` before opening any CSI application or model.

## What you can do

### Supported CSI products

| CSI Software | Key Workflows Supported | Highlight MCP Tools |
| --- | --- | --- |
| **ETABS** (`.edb`) | Multi-story grids, story drifts/shears/overturning/stiffness, centers of mass & rigidity, diaphragm audits, opt-in **ASCE 7-22 / EC8** torsional & soft-story screening, pier/spandrel tables, and **GPU viewport screenshots** via Windows Graphics Capture. | `stories` · `audit_story_results` · `capture_model_view` · `get_pier_spandrel_results` |
| **SAP2000** (`.sdb`) | 2D/3D frame, truss, cable & shell modeling via OAPI/tables, modal mass participation, buckling factors, pushover curves, nonlinear hinge states, time-history envelopes, and steel/concrete member design summaries. | `get_buckling_factors` · `get_pushover_steps` · `get_time_history_envelope` · `inspect_sap_member` |
| **CSiBridge** (`.bdb`) | Parametric bridge generation (`NewBridgeModel`), layout/deck/bearing/bent summaries, moving load & prestress tendon audits, staged construction `Mdnc`/`Mdc` checks, superstructure/substructure cut forces, and resumable batched concrete bridge design. | `bridge_summary` · `audit_bridge_demands` · `validate_staged_construction` · `start_bridge_design_job` |
| **All three products** | One-call `review_model` (HTML + multi-sheet numeric Excel + PDF + JSON), **6-DOF live equilibrium** (global forces & moments including local-axis frame loads & area/frame self-weight), **SVG & PNG overlays** (deformed shape, `M3`, `V2`, `P`, utilization), model/review diffing, streaming CSV table export, checkpoints, and hash-chained audit logs. | `review_model` · `check_equilibrium` · `render_frame_view` · `compare_analysis_results` · `material_takeoff` |

### Why engineers use csix

- **One gateway for all three CSI apps — or one unified server:** Run per-product servers (`--product etabs|sap2000|csibridge`) or a single unified server (`--product all` / `install.ps1 -Unified`) with `127` full tools or `18` low-token `compact` tools (~76–81% smaller MCP schema).
- **Direct visual feedback in chat:** `render_frame_view` draws up to 2,000 frames with story/group/elevation filters, slab/wall outlines, support triangles, and **deformed / M3 / V2 / P / utilization overlays** — returning SVG and optional PNG MCP `image` blocks. `capture_model_view` screenshots visible SAP2000, CSiBridge, and **ETABS 22.7 DirectX viewports** via Windows Graphics Capture without reading other desktop windows.
- **Engineering safety & provenance built in:** Explicit `confirm_execution` / `confirm_destructive` gates, PID & model-path pinning, local model checkpoints, tamper-evident JSONL change ledgers, `configuration_doctor`, and honest separation between checked evidence and engineering judgment.
- **Fast local C# gateway + optional in-process plugins:** Connects via standard Windows COM out of the box, or through optional .NET 8 in-process CSI plugins over a token-authenticated local named pipe supporting up to 4 concurrent clients (e.g., Codex + CLI side by side) with minimize-to-tray HUD.

## Showcase

### From a plain-English question to a verified result

> “For bridge BOBJ1, show the minimum and maximum bending moment M3 at cut 8 under moving load MOVE1. Include the units and leave the model unchanged.”

Measured on a **24 m concrete box girder** in CSiBridge 27.1.0:

| Bridge | Cut | Load case | Minimum M3 | Maximum M3 |
| :--- | ---: | :--- | ---: | ---: |
| `BOBJ1` | 8 | `MOVE1` | 0.00 kN·m | **5,446.52 kN·m** |

<details>
<summary><strong>See the tool call behind the answer</strong></summary>

First confirm the active file and units. Ask `get_bridge_super_cut_results` for `kind="locations"` to check the 1-based cut indices, then call:

```json
{
  "bridge_name": "BOBJ1",
  "kind": "forces",
  "cut_index": 8,
  "cases": ["MOVE1"]
}
```

Read the `Min` and `Max` rows separately. Compare across all cuts to find the governing moment on the bridge.

</details>

<details>
<summary>Watch the CSiBridge 27 desktop demo recording</summary>

![Five-step desktop recording of a three-span CSiBridge model, from connection to results](docs/images/csibridge-mcp-demo.gif)

Recorded on a 30 + 42 + 30 m three-span bridge model (earlier v1.3.0 UI/tool count).

</details>

### Prompts to try on your own ETABS, SAP2000, or CSiBridge model

Open a **copy** of a solved model and ask your AI client to confirm the file path and units first.

| Product | Example prompt | Tools used |
| --- | --- | --- |
| **ETABS** | “Audit `WIND` in X under `ASCE7-22` with allowable drift `0.020`. Show torsional irregularity ratios, soft-story stiffness, and render a deformed XZ view as an image.” | `audit_story_results` · `render_frame_view` |
| **SAP2000** | “Run a 6-DOF equilibrium check on `DEAD`, plot the `M3` bending moment diagram in XZ, and check the first 5 modal periods and cumulative mass participation.” | `check_equilibrium` · `render_frame_view` · `modal_summary` |
| **CSiBridge** | “Summarize spans, deck sections, bearings and pending updates, audit moving loads and prestress tendons, and check `BOBJ1` staged construction dependencies.” | `bridge_summary` · `audit_moving_loads` · `audit_prestress` · `validate_staged_construction` |
| **All three** | “Review the open analyzed model for `DEAD` and `LIVE`, export HTML/Excel/PDF/JSON, and compare the new `review.json` against yesterday's revision.” | `review_model` · `compare_analysis_results` |

## Get started

### Option A — Ask your AI assistant to install it

If your assistant (Codex, Claude Code, etc.) has local terminal access, paste this prompt (adjust product/client/profile as needed):

```text
Install the latest stable Windows release from https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp
for ETABS in Codex. Verify the ZIP checksum and check for .NET 10 Desktop Runtime.
Use the results profile with read-only access. Preserve my other servers.
Run only the headless self-test and show the version and tool count.
Do not start CSI applications or open models.
```

### Option B — Install manually on Windows

#### 1. Prerequisites

- **Windows x64** with [Microsoft .NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (*Desktop Runtime*; the SDK is only needed if building from source).
- An **MCP client** such as **Claude Code**, **Codex**, **Claude Desktop**, **Antigravity**, **Cursor**, or **VS Code** (or use the standalone PowerShell CLI without any chat client).
- A **licensed local installation** of **ETABS**, **SAP2000**, and/or **CSiBridge** (you only need the product(s) you use).

#### 2. Download, extract, and self-test

Download `csix-vX.Y.Z-win-x64.zip` from the [latest release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/latest) and extract it to a permanent folder (for example `C:\Tools\csix-mcp`). Open PowerShell in that folder and run the headless self-test:

```powershell
.\csix\csix.exe --product etabs     --profile full --selftest
.\csix\csix.exe --product sap2000   --profile full --selftest
.\csix\csix.exe --product csibridge --profile full --selftest
```

Confirm `"headless_mcp_handshake_ok": true` and `"available": true` for each product you have installed. The self-test does not launch CSI or consume a license.

#### 3. Configure your MCP client & register CSI plugins

Save your work and close the clients and CSI apps you want to configure. Preview first with `-WhatIf`, then run one of the commands below:

```powershell
# Safe read-only ETABS inspection in Codex
.\install.ps1 -Client codex -Product etabs -Profile results -ReadOnly

# All three CSI products in Codex and Claude Code (full toolset)
.\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
.\install.ps1 -Client codex,claude-code -Product all -Profile full

# Single unified server with the low-token compact profile (18 tools total)
.\install.ps1 -Client codex,claude-code -Product all -Profile compact -Unified
```

Useful installer flags:
- `-Client` accepts `codex`, `claude-code`, `claude` (Claude Desktop), `antigravity`, `cursor`, and `vscode` (comma-separated).
- `-SkipPlugins` leaves CSI settings untouched (COM still works).
- `-PluginsOnly` / `-UnhidePlugins` repairs or unhides CSI **Tools → csix MCP** entries across all installed CSI major versions.
- `-PruneOldVersions` safely removes unused older sibling `v*` install folders.
- `-BridgeLongRun` extends gateway (`1800s`) and client (`2100s`) deadlines for long CSiBridge design batches.

See [docs/setup.md](docs/setup.md) for manual JSON/TOML entries, profiles, and `.csix.bak` rollback.

#### 4. Verify in chat

Restart your client, start a new chat, and run a safe read-only check before making any edits:

> Attach to the open ETABS model. Show its file path, units, and story list. Do not edit, save, or run analysis.

## Latest release highlights

### v3.2.2 — Locale hardening, Tomlyn 2.x, Cursor/VS Code setup & MCP instructions

[Compare v3.2.1…v3.2.2](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/compare/v3.2.1...v3.2.2)

- **Decimal-comma locale safety (`CA1305`) & reliability fixes:** All numeric conversions (`CsiBridgeCom.ConvertArg`, results/modal/equilibrium/doctor parsers) now use `CultureInfo.InvariantCulture`; fixed `SapDiagnostics` cleanup exception masking (`CA2219`); fixed `review_model` progress denominator for multi-case ETABS and multi-bridge CSiBridge reviews.
- **Expanded MCP client support:** `install.ps1` and `configuration_doctor` now support **Cursor** (`~/.cursor/mcp.json`) and **VS Code** (`%APPDATA%\Code\User\mcp.json`), and `configuration_doctor` now also audits **Claude Desktop** (`claude_desktop_config.json`) when configured.
- **Ecosystem & protocol polish:** Upgraded `Tomlyn` (`0.19.0` → `2.11.6`), added product- and mode-aware `instructions` to the MCP `initialize` response, and refreshed `CSiBridge.Mcp/SKILL.md` for v3.2 workflows.

### v3.2.1 — 6-DOF live equilibrium, unified-mode polish & HUD progress

[Compare v3.2.0…v3.2.1](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/compare/v3.2.0...v3.2.1)

- **Full 6-DOF live equilibrium & local-axis frame loads:** `check_equilibrium(from_model=true)` checks global force (`FX`/`FY`/`FZ`) and moment (`MX`/`MY`/`MZ` about CSI's `BaseReact` origin, handling CSI's `ParamMy` COM alias) balance across joint forces/moments, global/projected/gravity/local frame distributed & point loads (via self-verified `FrameObj.GetTransformationMatrix`), area uniform loads, and frame + area self-weight (live-verified to `< 1.2×10⁻¹²` residual on SAP2000 27.1.0).
- **Unified `--product all` polish:** `CsiDocs` (`search_api`, `api_doc`, `list_manuals`), `WorkflowSuggestions`, and `benchmark_tools` follow `SwitchProduct(...)` dynamically, and `configuration_doctor` recognizes unified `csi-all` registrations.
- **Toast HUD live progress:** `ActivityToast` shows live throttled step/batch progress from `notifications/progress`.

### v3.2.0 — Overlays, ETABS GPU capture, multi-sheet reports & unified mode

[Compare v3.1.0…v3.2.0](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/compare/v3.1.0...v3.2.0)

- **ETABS GPU viewport capture:** `capture_model_view` falls back to Windows Graphics Capture (`WindowsGraphicsCapture`, never reading desktop pixels), capturing ETABS 22.7's DirectX Plan and 3-D views (`1200×651` live-verified).
- **Post-processing overlays in `render_frame_view`:** Pass `overlay` (`deformed`, `M3`, `V2`, `P`, or `utilization`) with `case` and optional `scale` to render diagrams in SVG and PNG (`include_image: true`).
- **Rich multi-sheet Excel & HTML reports:** `review_model` writes true Excel numeric cells (`t="n"`), splits `review.xlsx` into `Summary`, `Quantities`, `Reactions`, and `Extremes` sheets, and embeds an inline SVG preview with outcome badges in `review.html`.
- **Multi-client plugin pipe & visible-session recovery:** In-process plugins serve up to 4 concurrent local clients simultaneously, `RegistrationGuard` protects plugin entries on both visible and hidden gateway-started CSI sessions, and `configuration_doctor` checks every installed CSI major version.

### v3.1.0 — Compact profile, MCP images/progress/cancel & opt-in code screening

[Compare v3.0.1…v3.1.0](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/compare/v3.0.1...v3.1.0)

- **Low-token `compact` profile:** 18 daily-driver tools (~76–81% fewer schema characters than `full`).
- **MCP protocol upgrades:** `notifications/cancelled`, `notifications/progress`, native base64 PNG `image` content blocks, and product-aware error hints.
- **Scaled `render_frame_view` & engineering tools:** Up to 2,000 frames with `story`/`group`/`elevation` filters, slab/wall outlines, support markers; opt-in `ASCE7-22` / `EC8` / `allowable_drift` screening in `audit_story_results`; direct `review.json` diffing in `compare_models` / `compare_analysis_results`; dynamic CSI version discovery; plugin tray minimize & `pluginVersion` checks; `install.ps1 -PruneOldVersions`.

<details>
<summary><strong>Earlier release history (v2.4.0 – v3.0.1)</strong></summary>

- **v3.0.1** ([diff](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/compare/v3.0.0...v3.0.1)): Fixed false-positive unregistered plugin alarm in `configuration_doctor` after normal SAP2000/ETABS exit (`m_found=false`) and fixed `RegistrationGuard` recovery after such exits.
- **v3.0.0** ([release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v3.0.0)): Cross-product `review_model` workflow (HTML/XLSX/PDF/JSON), streaming `get_table(csv_path=...)`, result reuse cache in controlled hidden sessions, `benchmark_tools`, `capture_model_view`, collinear frame overlap detection in `material_takeoff`, and expanded bridge station-range / multi-bridge batching.
- **v2.7.0** ([release](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v2.7.0)): `render_frame_view`, `material_takeoff`, `audit_story_results` for ETABS, and `export_engineering_report` for bundled CSI verification examples.
- **v2.6.0 – v2.6.4** ([v2.6.4](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/releases/tag/v2.6.4)): SAP2000 buckling/pushover/time-history/member diagnostics, bridge design status & batch envelope queries, moving-load & prestress tendon audits, staged construction checks, and resumable sequential bridge design jobs.
- **v2.4.0 – v2.5.1**: Structural model inspection/audits (12 tools), `configuration_doctor`, `-BridgeLongRun` deadlines, SHA-256 source integrity & numerical verification matrix against published CSI examples, and traceable per-batch bridge diagnostics.

See [docs/verification.md](docs/verification.md) and [docs/development-roadmap.md](docs/development-roadmap.md) for full verification records and roadmap status.

</details>

## CSiBridge design coverage and limitations

For concrete box, tee, and precast I bridges, use the **full** or **analysis** profile with `-BridgeLongRun` (`--tool-timeout-sec 1800` and a longer client timeout). Run `run_analysis` and save in place with `save_model` in the same session before starting batches. Each batch produces a separate BDB and verified result tables. **Coverage verified** confirms that all requested groups and station sides produced results — it does not certify structural adequacy or produce a combined cross-batch governing envelope (combined reporting remains withheld pending independent controller equivalence).

Composite steel I-girder bridges require `generate_nllc: true` in `generate_default_bridge_loads` so CSiBridge generates staged non-composite (`Mdnc`) dead-load cases. `AASHTO LRFD 2024` is rejected in batch mode because CSiBridge 27.1 exposes only its status table.

| Model (CSiBridge 27.1.0) | Verified live | Scope / notes |
| --- | --- | --- |
| 24 m steel I-girder (`generate_nllc: true`) | Analysis (10 cases) + Strength & Service status 4 (11 AASHTO LRFD 2020 tables) | Structural adequacy requires engineering review. |
| 24 m steel U-girder | Strength & Service status 4 (9 tables) | Other sections/codes need separate verification. |
| 24 m precast I-girder | Staged analysis + 6 batches covering 104 request/demand-set pairs | Earlier unsplit design exceeded 125 s. |
| 12 m concrete flat slab | Flexure, shear & service-stress status 4 with result tables | Structural adequacy requires engineering review. |
| 24 m concrete box girder | 5 batches covering all 14 request/demand-set pairs | Earlier unsplit design exceeded 30 min. |
| 24 m concrete tee beam | 5 batches (plus station ranges, 2nd bridge & LRFD 2017 compared) | Combined cross-batch reporting remains disabled. |

## Safety and verification

- **Limit access:** Use `--read-only` or `--profile results` / `minimal` for inspection, and `--max-risk` for a hard permission ceiling.
- **Pin your target:** Use `switch_target` / `connect` with an explicit `pid` when multiple CSI instances are open.
- **Work on copies:** Destructive edits require `confirm_destructive: true`, solver/design runs require `confirm_execution: true`, and checkpoints require manual review before restoring.
- **Verify numbers independently:** Use `verify_analysis` (with reference reactions and tolerances), `check_equilibrium(from_model=true)`, and `diff_model_state` / `compare_analysis_results` after edits.
- **Release integrity:** Every release ZIP ships with a `.sha256` checksum and a GitHub Actions OIDC verification attestation. Source builds and offline regression tests run in CI on every PR (`0` warnings / `0` errors).

## Technical specifications

| Product | Desktop build verified | Model file | Local CSI OAPI DLL | Full-profile tools | Compact-profile tools |
| --- | --- | --- | --- | ---: | ---: |
| **CSiBridge** | 27.1.0 | `.bdb` | `CSiBridge1.dll` | 107 | 18 |
| **SAP2000** | 27.1.0 | `.sdb` | `SAP2000v1.dll` | 89 | 18 |
| **ETABS** | 22.7.0 | `.edb` | `ETABSv1.dll` | 87 | 18 |
| **Unified (`--product all`)** | All three above | `.bdb` / `.sdb` / `.edb` | Dynamic per product | 127 | 18 |

## Architecture

![Each gateway can connect to CSiBridge, SAP2000 or ETABS using COM or a matching in-process plugin](docs/images/csix-architecture.svg)

### Optional in-process CSI plugins

**Blue lines** show standard out-of-process Windows COM automation (works with zero plugin setup). **Dashed orange lines** show the optional in-process .NET 8 plugin running inside the CSI desktop app over a token-authenticated local named pipe (`in-process-pipe`, up to 4 concurrent clients, minimize-to-tray status window).

| Application | Plugin DLL | Menu location after registration |
| --- | --- | --- |
| **CSiBridge** | `CSiBridge.Plugin.dll` | Advanced → Tools → csix MCP |
| **SAP2000** | `SAP2000.Plugin.dll` | Tools → csix MCP |
| **ETABS** | `ETABS.Plugin.dll` | Tools → csix MCP |

> [!IMPORTANT]
> Each release ZIP bundles all three plugins built at the matching version. `install.ps1` registers them across all installed CSI major versions with user settings. Launch **csix MCP** from the CSI Tools menu (you can minimize its host window to the system tray) before attaching; otherwise `csix` automatically falls back to COM.

### Runtime & CLI

- **Gateway:** Single Windows x64 .NET 10 executable (`csix.exe`) serving stdio JSON-RPC MCP or direct shell commands (`csix.exe --product etabs cli list`).
- **Seven profiles:** `minimal`, `compact`, `modeling`, `analysis`, `results`, `advanced`, and `full`.
- **Defaults:** 300 s per-tool timeout (`--tool-timeout-sec`), 120,000-character response budget (larger payloads spill to a temp file), 12-hour cached read-only GitHub update check.
- **Privacy:** Runs 100% locally on your Windows PC. Only your chosen AI client decides what tool outputs are sent to your model provider.

## Documentation

| I want to… | Open |
| --- | --- |
| Connect Codex, Claude Code, Claude Desktop, or Antigravity | [Setup, profiles & rollback](docs/setup.md) |
| Browse all 11 toolsets and access levels | [Tool directory](docs/tools.md) |
| Follow worked structural engineering workflows | [Engineering guide](docs/engineering.md) |
| Use PowerShell CLI instead of MCP chat | [CLI examples (`SKILL.md`)](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/blob/main/CSiBridge.Mcp/SKILL.md) |
| Build from source, run tests, or inspect verification evidence | [Verification guide](docs/verification.md) · [Verification data](docs/verification-data/README.md) · [GitHub Actions](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/actions) |
| Review the development roadmap &amp; remaining scope | [Development roadmap](docs/development-roadmap.md) |
| Read the product brief &amp; design system tokens | [PRODUCT.md](PRODUCT.md) · [DESIGN.md](DESIGN.md) |

**Found a bug or want a feature?** [Open an issue](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/issues/new/choose) with your `csix` version, CSI product & build, MCP client, and steps to reproduce (strip private model paths and project data from logs). Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).

## License and credits

[MIT](LICENSE). Adapted from [rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp) by Vassilis K. Papanikolaou (AUTh). [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) inspired the gateway architecture, activity notifications, safety controls, and ToolBaker.

Unofficial community project. Computers and Structures, Inc. (CSI) owns the ETABS, SAP2000, and CSiBridge trademarks and does not endorse or support this project. Releases never redistribute proprietary CSI libraries or help files.
