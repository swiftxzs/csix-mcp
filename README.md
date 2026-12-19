# csix-mcp

Ask **Codex or Claude Code** to list the floors in an ETABS building, check how a SAP2000 frame vibrates, or find the largest bending moment at a CSiBridge section.

**csix-mcp** is a Windows program that connects your chat client to your structural engineering software. It uses the Model Context Protocol (MCP), a standard way for AI assistants to call tools. Your CSI application performs the engineering calculations. You decide which tools the assistant can use.

[![Build and verify](https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml/badge.svg)](https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/swiftxzs/csix-mcp)](https://github.com/swiftxzs/csix-mcp/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-128887)](LICENSE)

![Three schematic workflows showing a moving load on a cable-stayed bridge, frame sway and a selected building story](docs/images/csix-showcase.svg)

[Download for Windows x64](https://github.com/swiftxzs/csix-mcp/releases/latest) · [Client setup](docs/setup.md) · [Tool directory](docs/tools.md) · [Build and verification](docs/verification.md)

## Get started

### 1. Check what you need

- A **64-bit Windows PC** with [Microsoft .NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Choose **Desktop Runtime** on the download page. You only need the SDK if you plan to compile the project.
- **Codex or Claude Code** for chat. If you prefer typing commands in PowerShell, you can skip the client setup.
- A **licensed copy of the CSI application you use** for model work. You can start with just one product. The installation check works without opening a model.

### 2. Download and check the files

Download [csix-v2.2.1-win-x64.zip](https://github.com/swiftxzs/csix-mcp/releases/download/v2.2.1/csix-v2.2.1-win-x64.zip). Right-click the ZIP, select **Extract All**, and choose a permanent folder. The installer records that location. Keep the files together.

Open the extracted folder that contains `install.ps1`, `README.md` and the `csix` folder. Click the File Explorer address bar, type `powershell` and press **Enter**. Paste the line for your product.

```powershell
.\csix\csix.exe --product csibridge --profile full --selftest
.\csix\csix.exe --product sap2000   --profile full --selftest
.\csix\csix.exe --product etabs     --profile full --selftest
```

Look for `"version": "2.2.1"` and `"headless_mcp_handshake_ok": true`. That confirms the server can answer a client. If `available` is `false`, the server could not load the local CSI programming interface. Check the selected product and its installation before opening a model. The self-test does not check a license or run a solver.

### 3. Connect your chat client

Close the clients you plan to configure. In the same PowerShell window, choose **one** setup below.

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

### 4. Ask your first question

Reopen your client and start a new chat. Try this before connecting to a model.

> List the CSI tools available to you. Group them by product. Do not open an application or run any tools.

When you are ready, open a **copy** of a model in the matching CSI application. For example, with one ETABS model open, ask the following.

> Attach to the open ETABS model. Show its file path and units, then list the story names and elevations. Do not edit, save or analyze the model.

If the client cannot see the tools, [check the server entries](docs/setup.md#verify-without-starting-csi). If you move the extracted folder, rerun the installer from its new location.

## Technical specifications

| Product | Desktop version tested | Model file | Local API library | Full-profile tools |
| --- | --- | --- | --- | ---: |
| CSiBridge | 27.1 | `.bdb` | `CSiBridge1.dll` | 52 |
| SAP2000 | 27.1 | `.sdb` | `SAP2000v1.dll` | 44 |
| ETABS | 22.7 | `.edb` | `ETABSv1.dll` | 45 |

These are the versions used in earlier model tests. Other releases may expose different API methods. The totals include 44 shared tools. CSiBridge adds eight bridge tools and ETABS adds `stories`. Read-only mode and narrower profiles reduce the list.

| Component | How it works |
| --- | --- |
| Gateway | `csix.exe` runs on Windows x64 using C# and .NET 10. One installation serves all three products. |
| Client connection | Each configured entry starts a local process. MCP requests and replies use JSON-RPC over standard input and output (stdio). No server port is needed. |
| CSI connection | The gateway uses Windows COM automation to call the installed application. The optional [CSiBridge 27 plugin](docs/verification.md#csibridge-plugin) runs inside CSiBridge on .NET 8 and communicates over an authenticated local named pipe. |
| Access | Five [profiles](docs/setup.md#choose-a-profile) select tools. `-ReadOnly` filters out write-capable tools. `-NoToast` hides desktop notifications. |
| Limits | The gateway defaults to 300 seconds per tool and a response budget of 120,000 characters. Use table filters or CSV export for large datasets. |
| Results | Check the current model units. Modal periods are in seconds, frequencies in hertz and cumulative mass ratios are fractions. |
| Privacy | The gateway checks GitHub for release updates. Your chat client determines which model data reaches its AI provider. Review its settings before using confidential files. |

Prefer a terminal? The **command-line interface (CLI)** lets you call a tool directly. Run `.\csix\csix.exe --product etabs cli list` to see commands without opening ETABS.

## Showcase

These examples use existing results. Start by asking the client to attach to the intended model, show its path and units, and stop if either is unexpected. The animated drawings above are illustrations. The numbers below come from earlier temporary-model runs.

### CSiBridge · Find the moving-load envelope

> List the cuts on BOBJ1. For cut 8, show both MOVE1 envelope rows with their step types and M3 values. Keep the model unchanged.

Use `get_bridge_super_cut_results` with `kind="locations"` to check the one-based cut index. Then request forces with these arguments.

```json
{"bridge_name":"BOBJ1","kind":"forces","cut_index":8,"cases":["MOVE1"]}
```

On a 24 m concrete box girder, cut 8 returned **0.00 kN·m** for the minimum M3 and **5,446.52 kN·m** for the maximum. These values apply only to cut 8. Compare all cuts to find the maximum across the bridge.

<details>
<summary>Watch the earlier CSiBridge 27 desktop recording (v1.3.0)</summary>

![Five-step desktop recording of a separate three-span CSiBridge model, from connection to results](docs/images/csibridge-mcp-demo.gif)

The recording uses a separate 30 + 42 + 30 m bridge. Its server name and tool count predate v2.2.0.

</details>

### SAP2000 · Check the first mode

> Find the solved eigenvalue case. Report the first period, frequency and final cumulative X and Y mass fractions. Flag missing results and leave the solver idle.

`modal_summary` accepts `{"cases":["CSIXMODES"]}`. Substitute the case name from `list_load_cases`. The 3 m cantilever example returned **3 modes** and a first period of **0.7413 s**. A cumulative mass fraction of `1.0` means 100%.

### ETABS · Locate the governing story drift

> List the stories and heights. For the selected lateral case, identify the largest absolute drift in each direction. Include the story, load case and step in the answer.

Use `stories` for elevations and heights, then `get_results` with `{"function":"story_drifts","cases":["EQX"]}`. Replace `EQX` with a solved case. Keep the original rows when identifying the governing story. An envelope alone can lose the row context.

## Before changing a model

- **Limit access.** Add `--read-only` for inspection. Profiles control tool visibility. Even `minimal` includes tools that can edit a model.
- **Confirm the target.** Use `connect` with a PID when several instances are open. Check `status` and `preflight_check` before saving a checkpoint or making changes.
- **Check completion.** When you pass `cases` to `run_analysis`, inspect `requested_cases_finished` and `incomplete_requested_cases` before using results. A solver call can return successfully while a case remains unfinished.
- **Review changes.** Compare `snapshot_model_state` and `diff_model_state`. If a request times out, [check the model before retrying](docs/verification.md#timeouts-and-safe-retries).

## License and credits

[MIT](LICENSE). Adapted from [rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp) by Vassilis K. Papanikolaou (AUTh). [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) inspired the gateway architecture, activity notifications, safety controls and ToolBaker.

Unofficial project. Computers and Structures, Inc. (CSI) owns the CSiBridge, SAP2000 and ETABS trademarks and does not endorse or support this project. The distribution excludes proprietary CSI libraries and help files.
