<p align="center">
  <img src="docs/images/csix-mark.svg" width="112" height="112" alt="Cross-braced structural frame" />
</p>

<h1 align="center">csix-mcp</h1>

<p align="center">
  <strong>Ask questions about your structure. Get answers from your model.</strong><br/>
  Connect Codex, Claude Code and other AI clients to CSiBridge, SAP2000 and ETABS.
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/csix-mcp/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/swiftxzs/csix-mcp?color=007d8c" /></a>
  <a href="https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml"><img alt="Build and verification" src="https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml/badge.svg" /></a>
  <a href="#technical-specifications"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-1674ca" /></a>
  <a href="#architecture"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-6744b2" /></a>
  <a href="docs/tools.md"><img alt="11 toolsets" src="https://img.shields.io/badge/MCP-11%20toolsets-087e82" /></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-365469" /></a>
</p>

<p align="center">
  <a href="https://github.com/swiftxzs/csix-mcp/releases/latest"><strong>Download for Windows</strong></a> &nbsp;·&nbsp;
  <a href="#get-started">Get started</a> &nbsp;·&nbsp;
  <a href="#showcase">Showcase</a> &nbsp;·&nbsp;
  <a href="#technical-specifications">Specs</a> &nbsp;·&nbsp;
  <a href="docs/tools.md">Tools</a> &nbsp;·&nbsp;
  <a href="#documentation">Docs</a>
</p>

![Illustrations of a moving load on a cable-stayed bridge, a swaying frame and a selected building story](docs/images/csix-showcase.svg)

**csix-mcp** lets you work with a structural model from a chat or a terminal. Ask for story heights, compare load cases or export a table. Your AI client calls local tools through the **Model Context Protocol (MCP)**. Your installed CSI application performs the engineering calculations.

> [!TIP]
> **New to MCP?** Start with [read-only setup](#get-started). You can check the connection without opening a model, and you only need the CSI product you use.

## Showcase

### From a question to a bridge result

> “For bridge BOBJ1, show the minimum and maximum bending moment M3 at cut 8 under moving load MOVE1. Include the units and leave the model unchanged.”

An earlier test on a **24 m concrete box girder** returned these values. A cut is a section through the bridge where the software reports forces and moments.

| Bridge | Cut | Load case | Minimum M3 | Maximum M3 |
| :--- | ---: | :--- | ---: | ---: |
| `BOBJ1` | 8 | `MOVE1` | 0.00 kN·m | **5,446.52 kN·m** |

The maximum applies to **cut 8**. Compare results across all cuts to find the largest moment anywhere on the bridge.

<details>
<summary><strong>See the tool call behind the answer</strong></summary>

First confirm the active file and units. Ask `get_bridge_super_cut_results` for `kind="locations"` to check the cut numbers, which start at 1. Then call the same tool with the following arguments.

```json
{
  "bridge_name": "BOBJ1",
  "kind": "forces",
  "cut_index": 8,
  "cases": ["MOVE1"]
}
```

Read the `Min` and `Max` rows separately. The bridge, case and cut identifiers come from this example model.

</details>

<details>
<summary>Watch the earlier CSiBridge 27 desktop recording (v1.3.0)</summary>

![Five-step desktop recording of a separate three-span CSiBridge model, from connection to results](docs/images/csibridge-mcp-demo.gif)

The recording uses a separate 30 + 42 + 30 m bridge. Its server name and tool count predate v2.2.0.

</details>

### Try it on your own model

These examples use the `full` profile. Open a copy of a solved model and ask your client to confirm the file path and units first. Replace the example case names with yours.

| Product | Prompt to try | Tools to look for |
| --- | --- | --- |
| **CSiBridge** | “List my spans, deck sections and bearings. Which bridge objects have pending updates?” | `bridge_summary` |
| **SAP2000** | “Find the first vibration period and frequency. How much mass participates in X and Y across all modes?” | `list_load_cases` · `modal_summary` |
| **ETABS** | “For EQX, which story has the largest absolute drift in each direction? Include its elevation and the governing step.” | `stories` · `get_results` |

<details>
<summary><strong>How to interpret the SAP2000 and ETABS results</strong></summary>

**SAP2000.** Pass a solved modal case such as `{"cases":["CSIXMODES"]}` to `modal_summary`. An earlier 3 m cantilever example returned **3 modes** and a first period of **0.7413 s**. The cumulative mass ratios are fractions, so `1.0` means 100%.

**ETABS.** Use `stories` for elevations, then `get_results` with `{"function":"story_drifts","cases":["EQX"]}`. Keep the original result rows so that the story, direction and step stay attached to each drift value.

</details>

## Get started

### Ask your assistant to install it

If your assistant can use a local terminal, copy this prompt. Replace the product and client names as needed.

```text
Install the latest stable Windows release from https://github.com/swiftxzs/csix-mcp
for ETABS in Codex. Verify the ZIP checksum and check for .NET 10 Desktop Runtime.
Use the results profile with read-only access. Preserve my other servers.
Run only the headless self-test and show the version and tool count.
Do not start CSI applications or open models.
```

### Install it yourself

#### 1. Check what you need

- A **64-bit Windows PC** with [Microsoft .NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Choose **Desktop Runtime** on the download page. You only need the SDK if you plan to compile the project.
- **Codex or Claude Code** for chat. If you prefer typing commands in PowerShell, you can skip the client setup.
- A **licensed copy of the CSI application you use** for model work. You can start with just one product. The installation check works without opening a model.

#### 2. Download and check the files

Download the Windows x64 ZIP from the [latest published release](https://github.com/swiftxzs/csix-mcp/releases/latest). Right-click the ZIP, select **Extract All**, and choose a permanent folder. The installer records that location. Keep the files together.

Open the extracted folder that contains `install.ps1`, `README.md` and the `csix` folder. Click the File Explorer address bar, type `powershell` and press **Enter**. Paste the line for your product.

```powershell
.\csix\csix.exe --product csibridge --profile full --selftest
.\csix\csix.exe --product sap2000   --profile full --selftest
.\csix\csix.exe --product etabs     --profile full --selftest
```

Check that `version` matches the downloaded release and look for `"headless_mcp_handshake_ok": true`. That confirms the server can answer a client. If `available` is `false`, the server could not load the local CSI programming interface. Check the selected product and its installation before opening a model. The self-test does not check a license or run a solver.

#### 3. Connect your chat client

Save your work and close the clients and CSI applications you want to configure. In the same PowerShell window, choose **one** setup below.

The installer adds a **csix MCP** menu entry for each selected product with an existing settings file. It does not start CSI or activate plugins. Add `-SkipPlugins` to leave all CSI settings untouched.

**First time using ETABS with Codex?** This example limits the server to inspection tools.

```powershell
.\install.ps1 -Client codex -Product etabs -Profile results -ReadOnly
```

**Want all three products in both clients?** Preview the changes with the first line. Run the second line to apply them. This configuration enables tools that can edit models and start analyses.

```powershell
.\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
.\install.ps1 -Client codex,claude-code -Product all -Profile full
```

For just one client, use `-Client codex` or `-Client claude-code`. For just one product, replace `all` with `csibridge`, `sap2000` or `etabs`. If PowerShell blocks the script, follow the manual steps for [Codex](docs/setup.md#codex) or [Claude Code](docs/setup.md#claude-code). You can also configure [Claude Desktop and Antigravity](docs/setup.md#claude-desktop-and-antigravity).

Look for a registration message for each selected application. If the installer skips one, you can still use COM. See [registration and rollback](docs/setup.md#plugin-registration) for details.

#### 4. Ask your first question

Reopen your client and start a new chat. Try this before connecting to a model.

> List the CSI tools available to you. Group them by product. Do not open an application or run any tools.

When you are ready, open a **copy** of a model in the matching CSI application. For example, with one ETABS model open, ask the following.

> Attach to the open ETABS model. Show its file path and units, then list the available tables that mention stories. Do not edit, save or analyze the model.

If the client cannot see the tools, [check the server entries](docs/setup.md#verify-without-starting-csi). If you move the extracted folder, rerun the installer from its new location.

## v3.2.1 6-DOF live equilibrium, unified-mode polish and HUD progress

[Review the changes since v3.2.0](https://github.com/swiftxzs/csix-mcp/compare/v3.2.0...v3.2.1).

- **Full 6-DOF live equilibrium & local-axis frame loads.** `check_equilibrium(from_model=true)` now checks global moment equilibrium (`MX`/`MY`/`MZ` about CSI's `BaseReact` origin, handling CSI's `ParamMy` COM alias) alongside forces, and integrates local-axis frame loads (`Dir` 1/2/3 via self-verified `FrameObj.GetTransformationMatrix`) and trapezoidal moment integrals (live-verified to `< 1.2×10⁻¹²` residual on SAP2000 27.1.0).
- **Unified `--product all` polish.** `CsiDocs` (`search_api`, `api_doc`, `list_manuals`), `WorkflowSuggestions`, and `benchmark_tools` now follow `SwitchProduct(...)` dynamically; `configuration_doctor` recognizes unified `csi-all` registrations without flagging individual product entries as missing.
- **Toast HUD live progress.** `ActivityToast` now displays throttled step/batch progress messages from `notifications/progress` and uses the active product name from startup.

## v3.2.0 Overlays, ETABS GPU capture, full live equilibrium, multi-sheet reports and unified mode

[Review the changes since v3.1.0](https://github.com/swiftxzs/csix-mcp/compare/v3.1.0...v3.2.0).

- **ETABS GPU viewport capture.** `capture_model_view` now falls back to Windows Graphics Capture (`WindowsGraphicsCapture`) without reading desktop pixels, capturing ETABS 22.7's hardware-accelerated 3D/plan views cleanly (`1200x651` verified live).
- **Post-processing overlays in `render_frame_view`.** Pass `overlay` (`deformed`, `M3`, `V2`, `P`, or `utilization`) with `case` and optional `scale` to render deformed shapes, bending/shear/axial diagrams or utilization heatmaps in both SVG and PNG (`include_image: true`).
- **Complete live equilibrium.** `check_equilibrium` with `from_model: true` now integrates joint forces, frame distributed/point loads, area uniform loads, and frame + area self-weight (verified to `< 10⁻¹¹ kN` residual live on SAP2000 27 and ETABS 22.7).
- **Rich multi-sheet Excel & HTML reports.** `review_model` now writes genuine numeric Excel cells (`t="n"`), splits workbooks into `Summary`, `Quantities`, `Reactions` and `Extremes` tabs, and embeds an inline SVG model preview with outcome badges in `review.html`.
- **Unified single-server mode (`--product all` / `install.ps1 -Unified`).** Run one gateway process across CSiBridge, SAP2000 and ETABS (`127` full / `18` compact tools) without duplicating shared schemas.
- **Multi-client plugin pipe & visible-session recovery.** In-process plugins now serve up to 4 concurrent local pipe clients simultaneously (verified live on CSiBridge 27), `RegistrationGuard` now protects plugin registrations on both visible and hidden gateway-started CSI sessions (verified live on SAP2000 27 and ETABS 22.7), `configuration_doctor` inspects all discovered CSI major versions, and MCP progress notifications now stream during `run_analysis`, `run_bridge_design_batches`, `audit_structural_model` and `material_takeoff`.

## v3.1.0 Compact profile, MCP images, live screening and dynamic CSI discovery

[Review the changes since v3.0.1](https://github.com/swiftxzs/csix-mcp/compare/v3.0.1...v3.1.0).

- **Compact profile (`--profile compact`).** Exposes 18 daily-driver tools (~76–81% fewer schema characters than `full`) for lower prompt overhead in Codex and Claude Code.
- **MCP progress, cancellation and native image blocks.** Honors `notifications/cancelled`, emits `notifications/progress` during `review_model`, uses product-specific error hints and returns base64 PNG MCP `image` blocks when `include_image: true` is passed to `render_frame_view` or `capture_model_view`.
- **Scaled-up `render_frame_view`.** Supports up to 2,000 frames, `story`/`group`/`elevation` filters, optional area outlines (`include_areas: true`) and support symbols (`include_supports: true`).
- **Engineering workflows.** `audit_story_results` adds opt-in `standard` (`ASCE7-22`, `EC8`) and `allowable_drift` screening with clause citations; `compare_models` / `compare_analysis_results` can diff two `review.json` files directly; `check_equilibrium` adds `from_model: true` for live global force checks.
- **Dynamic CSI discovery & plugin tray UI.** `install.ps1`, `configuration_doctor` and `RegistrationGuard` now discover CSI major versions dynamically instead of hardcoding 27/22. Running plugins report `pluginVersion` and minimize to the system tray. `install.ps1 -PruneOldVersions` safely removes unused older version folders.

## v3.0.1 Plugin registration fix

`configuration_doctor` no longer reports SAP2000 and ETABS plugins as unregistered after those programs close normally. The gateway also restores plugin entries that a hidden session removes after such an exit. [Review the changes since v3.0.0](https://github.com/swiftxzs/csix-mcp/compare/v3.0.0...v3.0.1).

## v3.0.0 One review workflow for all three products

[Download v3.0.0 for Windows x64](https://github.com/swiftxzs/csix-mcp/releases/tag/v3.0.0) or [review the changes since v2.7.0](https://github.com/swiftxzs/csix-mcp/compare/v2.7.0...v3.0.0).

After running analysis, ask for a review of the open model. `review_model` inspects the geometry and quantities, verifies the named cases, extracts signed force extremes and runs the product's own checks. It writes HTML, Excel, PDF and JSON.

```json
{"cases":["DEAD"]}
```

Every step reports `ok`, `attention`, `unsupported`, `skipped` or `failed`. Read the notes on each step. The review does not run analysis or design, and it is not a design verdict. [Stages and limits](docs/tools.md#review-a-model).

**Also new since v2.7.0**

- **Large tables.** `get_table` with `csv_path` [streams CSI's own file](docs/tools.md#export-large-tables) and checks every row.
- **Result reuse.** `get_results` can [reuse rows](docs/tools.md#result-reuse) in hidden sessions controlled by the gateway. Attached models are always read again.
- **Benchmarks.** `benchmark_tools` covers [table and result reads](docs/tools.md#benchmark-read-only-tools) with failures, memory and cache use. p95 and p99 are now null when there are too few runs.
- **Views.** `capture_model_view` [saves the visible SAP2000 or CSiBridge window](docs/tools.md#capture-the-application-window). ETABS 22.7 returned empty views and is reported as unsupported. `render_frame_view` accepts `highlight`.
- **Quantities.** `material_takeoff` finds partial overlaps and reports net frame length.
- **Bridge batches.** Concrete batches accept [station ranges and models with several bridges](docs/verification.md#v300-bridge-scope). Tee sections were compared with uninterrupted designs. LRFD 2024 is rejected.

[See the live tests and coverage limits](docs/verification.md#v300-cross-product-review).

## v2.7.0 Frame views, quantities and reports

[Download v2.7.0 for Windows x64](https://github.com/swiftxzs/csix-mcp/releases/tag/v2.7.0) or [review the changes since v2.6.4](https://github.com/swiftxzs/csix-mcp/compare/v2.6.4...v2.7.0). The release includes the ETABS story audit and a frame drawing tool for all three products.

Use `render_frame_view` to draw a plan or elevation from frame coordinates. For example, ask for an XZ elevation of frames 1 and 2.

```json
{"plane":"XZ","frames":["1","2"]}
```

The SVG shows global frame centerlines. The tool works with a hidden window and leaves the CSI view and selection unchanged. Use `material_takeoff` for gross frame totals by section and material. It flags frames sharing both joints, reports end offsets and can count excluded openings. Check `missing_weight` in each section before using the subtotals.

Pass `{"inspect_openings":true}` to `material_takeoff` to check excluded areas. If `unknown_openings` is positive, CSI could not confirm every opening flag. A zero count of confirmed openings alone does not rule out openings.

For the bundled verification examples, `export_engineering_report` writes HTML, Excel, PDF and JSON with source references and outcome counts. [See the live tests and coverage limits](docs/verification.md#v270-inspection-and-reports).

### ETABS story and diaphragm audit

After analysis, use `audit_story_results` to compare saved results against the model's story list. For example, replace the case names below with your own.

```json
{"case":"WIND","direction":"X","modal_case":"Modal"}
```

Review floor elevations, shear, overturning moments, drift, stiffness, diaphragm IDs and center coordinates. The audit flags missing evidence and preserves native signs and row numbers. Check both the overall and per-story `issues` lists even when `available` is true. It does not classify code irregularities.

## v2.6.4 SAP2000 diagnostics

The [Windows x64 release](https://github.com/swiftxzs/csix-mcp/releases/tag/v2.6.4) adds four read-only tools to the SAP2000 analysis and results profiles. The modeling profile also includes member inspection.

For example, ask your client to find the minimum and maximum local U1 displacement at joint `2` in case `HISTORY` and report the U3 displacement at each controlling time. The equivalent tool arguments for `get_time_history_envelope` are below.

```json
{"case":"HISTORY","joint":"2","component":"U1"}
```

Replace the example names with your model’s case and joint IDs. Concurrent U3 values come from the same saved rows as the U1 extrema.

After analysis, use `get_buckling_factors` for signed factors by mode, `get_pushover_steps` for saved joint translations paired with global base reactions, or `get_time_history_envelope` for signed extrema and concurrent joint components. Each tool checks the case type and solver status. Save multiple steps for nonlinear static curves.

Use `inspect_sap_member` to read cable geometry or frame axial limits and hinge assignments. For a frame, request `steel`, `concrete_beam` or `concrete_column` after running the matching design. The gateway now preserves the current locked analysis after a successful SAP2000 design run and flags summaries without a governing combination. Review native warnings and errors before interpreting the summary. See the [live test coverage](docs/verification.md#v264-sap2000-diagnostics).

## v2.6.3 bridge design diagnostics

**For an open model**, call `get_bridge_design_status` with the exact bridge name, for example `{"name":"BOBJ1"}`. Each request shows its progress, visible station count and up to ten unsuccessful station rows with native messages. Use `get_bridge_design_diagnostics` to see demand counts and request-specific issues. Available results do not establish that a design passed.

**For a retained job**, use `get_bridge_envelope` in the full, analysis or results profile. This read-only query works without opening CSI. Choose one verified batch from an inactive job and replace the placeholder ID below.

```json
{"job_id":"<local job ID>","batch":1,"field":"DemandMin","limit":20}
```

The response preserves signed values, tied controls, concurrent quantities and source rows. To continue, pass `next_cursor` as `cursor` until the response omits it or returns null. [Query examples and limits](docs/tools.md#read-a-single-bridge-batch) cover station, girder and request filters.

### What the checks established

- Temporary copies of solved box, tee and precast models each returned three requests with eight visible station rows per request.
- An [independent replay](docs/verification.md#v263-request-diagnostics-and-batch-envelopes) matched 14,016 source traces across paginated queries and JSON and CSV exports.
- **Combined envelopes remain disabled.** In the [paired box test](docs/verification-data/README.md#v263-box-partition-review), all 480 displayed values matched the uninterrupted run. At 12 locations, separating the demand sets into smaller batches brought the uninterrupted controller back among the ties. The controlling combinations still depend on how the demands are grouped.

## v2.6.2 moving loads and prestress

Open the updated CSiBridge model and call either read-only tool with `{}`. Both are available in the full, modeling, analysis and results profiles.

- **Moving loads.** Use `audit_moving_loads` to trace visible moving cases through lane assignments, floating lanes, vehicle classes and general vehicles. Review `assignment_sample` for the lane and vehicle names behind each sampled assignment. Check CSI display filters before correcting a missing reference.
- **Prestress.** Use `audit_prestress` to check tendon geometry, section assignments, load patterns, jacking inputs and seven friction and loss fields. The tool reads the native tendon object API directly and distinguishes a zero loss value from a missing one.

Read `status` alongside `issues` and `unavailable`. A result of `checked` covers the supported inputs. A result of `incomplete` means the tool lacked evidence. If the status is `issues`, review the findings and any unavailable data.

### Live checks on CSiBridge 27.1.0

| Temporary model | Moving loads | Prestress |
| --- | --- | --- |
| Precast I-girder | Two floating lanes resolved | 16 tendons and 16 assignments checked |
| Concrete box | Two floating lanes resolved | Incomplete because the model had no tendon objects |
| Concrete tee | Two floating lanes resolved | Incomplete because the model had no tendon objects |

These audits run before analysis. They do not calculate effective prestress or verify design adequacy. See [supported inputs and limits](docs/tools.md#moving-load-and-prestress-audits) and [reproduction steps](docs/verification.md#v262-load-audits).

## v2.6.1 staged construction checks

Use `validate_staged_construction` before analysis to check visible construction stages and one bridge’s design dependencies. This read-only tool is available in the CSiBridge full, modeling, analysis and results profiles.

1. Open the updated model and call `validate_staged_construction` with `{"name":"BOBJ1"}`. Replace `BOBJ1` with the exact bridge object name.
2. Review `issues` and `warnings` alongside `checks_passed`. The tool checks stage order, inherited cases, group activation and removal, load pattern references and scale factors across the visible model. It also traces the selected bridge’s steel Mdnc and Mdc combinations to staged cases.
3. Use `inspect_construction_stages` to review the referenced definitions and operation rows. Empty CSI placeholder rows now count as zero stages and zero operations in the validator.

| Temporary CSiBridge model | Stages | Operations | Validation result |
| --- | ---: | ---: | --- |
| Steel I-girder | 5 | 17 | Passed |
| Steel U-girder | 5 | 15 | Passed |
| Precast I-girder | 4 | 12 | Passed |
| Steel I-girder with staged loads omitted | 0 | 0 | Flagged missing Mdnc and Mdc dependencies |

These [live tests](docs/verification.md#v261-staged-construction) checked model inputs before analysis. A passing result does not establish load transfer, convergence or structural adequacy. See [supported operations and limits](docs/tools.md#validate-staged-construction).

## v2.6.0 bridge recovery

CSiBridge can resume a stopped design from its last verified batch. For long runs, use the background tools in the full or analysis profile. Each job processes disposable copies sequentially.

1. Run analysis, save the BDB in place and call `start_bridge_design_job`. Keep the returned job ID and leave the source and analysis files unchanged.
2. Poll `get_bridge_design_job` from any gateway under the same Windows account. To stop a run, call `cancel_bridge_design_job` and wait for an inactive, cancelled job.
3. To resume an inactive failed or cancelled job, call `resume_bridge_design_job` with the original ID and bridge name. Poll the new ID. The gateway checks source files, CSI build, partition membership and retained output hashes before reusing verified results.

**Before closing CSiBridge**, follow the [source preservation steps](docs/verification.md#preserve-a-job-across-a-restart). A normal close can rewrite the BDB. The optional `preserve_job_id` close discards unsaved edits. If a job shows `timeout_unknown`, check for a running CSI process before attempting recovery.

Foreground runs now estimate deadline risk from completed design and verification cycles. The per-batch and gateway limits still apply independently.

### Live validation

| Temporary model | Batches | Unique assignments | Station status rows |
| --- | ---: | ---: | ---: |
| Precast I | 6 | 104 | 144 |
| Concrete box | 5 | 14 | 120 |
| Concrete tee | 5 | 14 | 120 |

All three runs completed without timeout warnings on CSiBridge 27.1.0.3731. In a separate box test, the gateway and CSiBridge restarted after cancellation. The new job reused the first batch byte-for-byte and completed the other four. [See the test procedure and limits](docs/verification.md#v260-bridge-recovery). Coverage alone cannot establish structural adequacy or equivalence to a single uninterrupted design.

This release also adds [expected ID checks for static equilibrium inventories](docs/tools.md#check-a-static-inventory) and traces global force and moment contributions.

## v2.5.1 bridge diagnostics

The [bridge diagnostic exporter](docs/tools.md#export-bridge-diagnostics-from-a-retained-job) adds one CSiBridge tool to the 99 in v2.5.0. It writes separate, provisional batch controls with source references. The [independent replay](docs/verification-data/README.md#v251-independent-control-audit) found 12 controller differences. Combined reporting remains disabled.

## Verification in the v2.5.0 source build

The [verification record](docs/verification-data/README.md) covers published CSI examples, numerical tolerances, solver settings and the bridge comparison matrix. Run `export_engineering_report` for the bundled examples. Bridge comparisons remain provisional, including cases with identical displayed values. Combined bridge reports are disabled.

Run `dotnet run --project RegressionTests -c Release -- --verify-matrix docs/verification-data` to check the saved evidence without opening CSI. See the [tool directory](docs/tools.md) for the expanded inventory and the [job recovery guide](docs/verification-data/README.md#migration-from-v244) for background design.

## What changed in v2.4.4

**Recover evidence after a stopped bridge job.** Each batch now completes read-back and records verified results before the next design starts. Use `list_bridge_design_jobs` and `get_bridge_design_job` to find the last verified batch and failure details. The [recovery guide](docs/verification.md#bridge-job-recovery) covers explicit scratch cleanup and when to leave files untouched.

**CSiBridge analysis profile.** Use `save_model` after analysis to record the same-session source inventory. Check the destination path before saving.

### Changes introduced in v2.4.3

**Bridge batch verification.** The gateway now checks SHA-256 fingerprints of the saved model and analysis files, compares reopened inputs and validates numerical result rows before reporting coverage. [Review the live tests and limitations](docs/verification.md#v243-development-validation).

**Upgrading from v2.4.2.** Run `run_analysis` and then `save_model` in place in the same gateway session before starting batches. In each `results.json`, read the table map under `tables`. Schema 2 adds source and assignment details under `evidence`.

### Changes introduced in v2.4.2

**Allow longer CSiBridge design runs.** Add `-BridgeLongRun` to the [installer command](docs/setup.md#long-running-csibridge-designs) for a 1,800-second gateway deadline and a 2,100-second client limit in Codex and Antigravity. Each native design still defaults to 300 seconds. Check `configuration_doctor` for conflicting deadlines and watch the remaining gateway time in `progress.log`.

The [live precast test](docs/verification.md#v242-live-batch-validation) reached final verification in 339 seconds, beyond the old 300-second gateway limit.

### Changes introduced in v2.4.1

**Run long concrete bridge checks in smaller batches.** The new `run_bridge_design_batches` tool works on copies of your last saved CSiBridge model. It keeps the full bridge length, splits the demand sets and retains the load combinations each group needs. [See the workflow and limits](docs/verification.md#batched-superstructure-design).

> Check that the saved bridge BOBJ1 is ready for design. Show me the path, units and demand assignments. Ask before running the batches. Afterwards, report missing station results and the folder containing each design.

**Keep solved models intact when saving.** CSiBridge and ETABS now use the current file for in-place saves. The gateway also [checks plugin registration](docs/setup.md#plugin-registration) after closing eligible hidden sessions it started.

### Structural inspection introduced in v2.4.0

**Inspect the structure before solving it.** All three products gain 12 read-only tools. Start with a question like “Which joints are disconnected from the frame and slab model? Show coordinates and support conditions. Don’t edit anything.”

| What to ask | What csix checks |
| --- | --- |
| “Find beams with this section near level 3.” | `query_objects` filters by section, material, group, joint coordinates or ETABS story. `get_object_properties` drills into one object. |
| “What should I review before analysis?” | `audit_structural_model` screens connectivity, duplicates, joint restraints, selected loads and response combinations. |
| “Which cases need investigation?” | `get_solver_diagnostics` returns case status and available CSI analysis messages. `summarize_results` includes the governing rows. |
| “Did CSI produce design results?” | `get_design_summary` locates available status and summary tables. Review the original tables for design decisions. |
| “Is the right plugin registered?” | `configuration_doctor` checks Codex and Claude Code user settings, executable versions and plugin visibility without connecting to CSI. |

**Fixes included from the v2.3.5 plan.** The gateway restores temporary result and table selections, sorts decimal-comma values numerically, protects exported spreadsheet cells and only advertises prompts whose tools are available. Composite steel requests get stricter Mdnc and Mdc assignment checks.

[Try the inspection workflow](docs/engineering.md#structural-inspection) · [Check or repair plugins](docs/setup.md#plugin-registration) · [See live verification](docs/verification.md#live-checks-for-this-release)

### Checking bridge design demands

`Mdnc` represents dead load applied before the deck and girders act together. For a composite steel design, check the staged cases before running design.

1. Find the bridge name with `bridge_summary`. For a **new** staged steel model, set `generate_nllc: true` when generating default loads. The gateway warns about possible missing staging and leaves your chosen setting in place.
2. Run `audit_bridge_demands` with `{"name":"BOBJ1"}`, substituting your bridge name. Review `issues` and `combination_cases`. Check existing assignments before regenerating defaults.
3. After a successful analysis, run `validate_bridge_design` with the same name. If `can_proceed` is false, resolve the reported issues first. This check can stop a saved workflow. It does not run design or certify capacity.

**Release checks.** The source projects for the gateway and all three plugins target `3.2.1`. GitHub Actions now checks their versions and commit, then exercises the packaged installer and plugin settings in temporary profiles on both Windows PowerShell and PowerShell 7.

**Plugin recovery.** Some hidden sessions can drop a plugin entry. From v3.0.1 the gateway also restores it when CSI cleared the `m_found` flag on an earlier exit. The doctor ignores that flag because the plugin still loads. After closing CSI, check `configuration_doctor` and use `.\install.ps1 -PluginsOnly -Product all` from the extracted release if needed. Add `-UnhidePlugins` to show hidden csix entries.

**Safer upgrades.** Setup checks all selected client configurations before writing. If a write fails, it tries to restore earlier files without overwriting outside edits. See [installer recovery](docs/setup.md).

**Check model paths before running a workflow.** Use full Windows paths and save in the product's native format. A workflow preview now catches relative paths and incompatible extensions before CSI opens a model. See [supported files](docs/tools.md).

**ETABS cold reopen.** A fresh gateway-started ETABS 22 session now initializes the requested units before opening a file over an unsaved blank model. The regression test checks a known 3 m frame after reopening, then verifies the reactions again after a load change.

**Spot a result mismatch.** Failed reference checks now report the case, component, expected value, measured value, absolute error and tolerance. After reopening a model, verify a known dimension and reaction before continuing.

**Workflows stop when a safety check fails.** A refused preflight or a failed prerequisite prevents later writes, even if a batch allows independent reads to continue. Snapshots also detect when the gateway reopens a model at the same path.

**Check the numbers behind a result.** For explicit analysis cases, csix reads the run flags back before starting the solver. Give `verify_analysis` a reference reaction and an absolute tolerance to see the expected value, measured value and difference side by side.

**Tested with temporary models in all three apps.** Static reactions matched hand calculations at two loads. P-Delta, modal and response-spectrum checks also passed. See the [test results and known warning](docs/verification.md#live-checks-for-this-release) for product versions and bridge checks.

> **Try it on an existing result.** “For my finished static case P, check the base reaction FX against −10 kN with a tolerance of 0.001 kN. Confirm the model and units first. Stop if the units differ or there’s more than one result step. Don’t rerun analysis.”

> [!IMPORTANT]
> **Upgrading from v2.2.2?** `minimal` and `results` now restrict access to inspection. Generic API calls require `advanced` or `full`. Existing analysis and design workflows need `confirm_execution:true`. Destructive operations require explicit confirmation and model replacement also requires the active path. Review saved workflows with `plan_only:true` before running them. Upgrade plugins alongside the gateway.

[Follow a worked example](docs/engineering.md) · [Read the v2.2.2 audit and remaining validation gaps](docs/guide-audit.md)

## Capabilities

| Task | What you can do | Example tools |
| --- | --- | --- |
| Inspect | Check the active model, its units and available load cases. | `status` · `list_load_cases` |
| Model | Create a blank model or edit an unlocked model through CSI tables. | `new_blank_model` · `edit_table` |
| Bridge design | Trace demand sets and verify analysis prerequisites. | `audit_bridge_demands` · `validate_bridge_design` |
| Analyze | Run selected cases and check which ones finished. | `preflight_check` · `run_analysis` |
| Review | Summarize results, filter table rows or export a CSV. | `summarize_results` · `get_table` |
| Track changes | Save a checkpoint and compare model states before and after an edit. | `save_checkpoint` · `diff_model_state` |
| Explore the API | Search installed help and check the arguments a method expects. | `search_api` · `api_doc` |

[Browse all 11 toolsets and their access levels →](docs/tools.md)

## CSiBridge design coverage and limitations

For box, tee and precast I bridges, use the **full** or **analysis** profile and set `--tool-timeout-sec 1800` for the whole operation. Allow enough time in the client too. Run `run_analysis` and save in place with `save_model` in this session first. Each batch produces a separate BDB and result tables. **Coverage verified** means that all requested groups and station sides produced results. It does not certify the structure or create a combined governing envelope.

**Check each design request separately.** Composite steel I-girder bridges require `generate_nllc: true` in `generate_default_bridge_loads` so CSiBridge generates staged non-composite (`Mdnc`) dead-load cases. These results cover temporary CSiBridge 27.1.0 models. A time limit leaves the request unverified.

| Model | What completed | What remains unverified |
| --- | --- | --- |
| 24 m steel I-girder (`generate_nllc: true`) | Analysis (10 cases) + **Strength and Service design returned status 4** with all 11 AASHTO LRFD 2020 result tables | Structural adequacy requires engineering review. |
| 24 m steel U-girder | Strength and Service returned status 4 with all nine expected tables | Other sections, codes and custom staging need separate checks. |
| 24 m precast I-girder | Staged analysis and six design batches covering 104 request and demand-set pairs | Earlier unsplit design exceeded 125 seconds. |
| 12 m concrete flat slab (earlier fixture) | Flexure, shear and service-stress requests returned status 4 with result tables | Structural adequacy requires engineering review. |
| 24 m concrete box girder | Five batches covered all 14 request and demand-set pairs | Earlier unsplit design exceeded 30 minutes. |
| 24 m concrete tee beam | Five batches covered all 14 request and demand-set pairs | Earlier unsplit design exceeded 105 seconds. |

The [regression checks](docs/verification.md#live-solver-regression-tests) require status 4 for every expected request and nonempty result tables. Inspect individual messages in **Bridge Super Design – Design Result Status** before relying on the outputs.

## Before changing a model

- **Limit access.** Add `--read-only` for inspection. Use `--max-risk` to set a host permission ceiling. The [permission table](docs/engineering.md#permissions-and-recovery) explains each level.
- **Confirm the target.** Use `connect` with a PID when several instances are open. Check `status` and `preflight_check` before saving a checkpoint or making changes.
- **Check completion.** `run_analysis` reports an error for missing or unfinished requested cases. Review solver warnings and independent reference values before relying on results.
- **Protect the original.** Some destructive operations save the active file before taking a checkpoint. Work on a copy. Checkpoints require manual recovery.
- **Review changes.** Compare `snapshot_model_state` and `diff_model_state`. If a request times out, [check the model before retrying](docs/verification.md#timeouts-and-safe-retries).

## Technical specifications

| Product | Desktop version tested | Model file | Local API library | Full-profile tools |
| --- | --- | --- | --- | ---: |
| CSiBridge | 27.1 | `.bdb` | `CSiBridge1.dll` | 107 |
| SAP2000 | 27.1 | `.sdb` | `SAP2000v1.dll` | 89 |
| ETABS | 22.7 | `.edb` | `ETABSv1.dll` | 87 |

These are the versions used in earlier model tests. Other releases may expose different API methods. The v3.0.0 source totals include 78 shared tools. Read-only mode and narrower profiles reduce the list.

## Architecture

![Each gateway can connect to CSiBridge, SAP2000 or ETABS using COM or a matching in-process plugin](docs/images/csix-architecture.svg)

### Optional in-process plugins

**Blue lines** show the standard Windows COM connection. It works without a plugin. **Dashed orange lines** show the optional route through a plugin running inside each CSI application. Use the DLL that matches your product.

| Application | Plugin DLL | Launch after registration |
| --- | --- | --- |
| CSiBridge 27 | `CSiBridge.Plugin.dll` | Advanced → Tools → csix MCP |
| SAP2000 27 | `SAP2000.Plugin.dll` | Tools → csix MCP |
| ETABS 22 | `ETABS.Plugin.dll` | Tools → csix MCP |

> [!IMPORTANT]
> Each release ZIP includes all three plugins built at the matching version. Registration adds a menu entry for any installed CSI major version with user settings. Launch the plugin from that menu (you can minimize its host window to the system tray) before attaching. See [live verification](docs/verification.md#live-checks-for-this-release) for the tested workflows.

When you attach, csix tries the selected product’s active plugins until one responds, then falls back to COM if none respond. If several models are open, specify `pid` to restrict both routes to the same instance. Starting a new application always uses COM.

Check `transport` in the connection response for `in-process-pipe` or `out-of-proc-com`. The tool list stays the same. The gateway only chooses a route when connecting. If a connection drops during an edit, check the model before retrying.

### Runtime and limits

| Component | How it works |
| --- | --- |
| Gateway | `csix.exe` runs on Windows x64 using C# and .NET 10. One installation serves all three products. |
| Client connection | Each configured entry starts a local process. MCP requests and replies use JSON-RPC over standard input and output (stdio). No server port is needed. |
| CSI connection | Each optional .NET 8 plugin communicates with the gateway over a local, token-authenticated named pipe specific to the product and process ID. |
| Access | Seven [profiles](docs/setup.md#choose-a-profile) (including low-token `compact`) select tools. `-ReadOnly` filters out write-capable tools. `-NoToast` hides desktop notifications. |
| Limits | The gateway defaults to 300 seconds per tool and a response budget of 120,000 characters. Use table filters or CSV export for large datasets. |
| Results | Check the current model units. Modal periods are in seconds, frequencies in hertz and cumulative mass ratios are fractions. |
| Privacy | The gateway checks GitHub for release updates. Your chat client determines which model data reaches its AI provider. Review its settings before using confidential files. |

Prefer a terminal? The **command-line interface (CLI)** lets you call a tool directly. Run `.\csix\csix.exe --product etabs cli list` to see commands without opening ETABS.

## Documentation

| I want to… | Open |
| --- | --- |
| Connect a client or undo an installation | [Setup and rollback](docs/setup.md) |
| Decide which tools to enable | [Profiles](docs/setup.md#choose-a-profile) · [Tool directory](docs/tools.md) |
| Use PowerShell instead of chat | [CLI examples](https://github.com/swiftxzs/csix-mcp/blob/main/CSiBridge.Mcp/SKILL.md) |
| Load a plugin in CSiBridge, SAP2000 or ETABS | [Plugin instructions](docs/verification.md#in-process-plugins) |
| Build the project or check test coverage | [Build and verification](docs/verification.md) · [GitHub Actions](https://github.com/swiftxzs/csix-mcp/actions) |

**Found a problem?** [Open an issue](https://github.com/swiftxzs/csix-mcp/issues/new/choose) with the csix version, CSI product and version, client, and steps to reproduce it. Remove private model paths and project data before sharing logs.

**Want to help?** Read the [contributing guide](CONTRIBUTING.md) for setup and checks.

## License and credits

[MIT](LICENSE). Adapted from [rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp) by Vassilis K. Papanikolaou (AUTh). [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) inspired the gateway architecture, activity notifications, safety controls and ToolBaker.

Unofficial project. Computers and Structures, Inc. (CSI) owns the CSiBridge, SAP2000 and ETABS trademarks and does not endorse or support this project. The distribution excludes proprietary CSI libraries and help files.
