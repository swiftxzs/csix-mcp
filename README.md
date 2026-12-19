# csix-mcp

Connect **CSiBridge, SAP2000 and ETABS** to your MCP client or terminal. Use one Windows executable to inspect a model, run selected cases and extract results through the installed CSI API.

[![Build and verify](https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml/badge.svg)](https://github.com/swiftxzs/csix-mcp/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/swiftxzs/csix-mcp)](https://github.com/swiftxzs/csix-mcp/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-128887)](LICENSE)

![Three schematic workflows showing a moving load on a cable-stayed bridge, frame sway and a selected building story](docs/images/csix-showcase.svg)

[Download for Windows x64](https://github.com/swiftxzs/csix-mcp/releases/latest) · [Client setup](docs/setup.md) · [Tool directory](docs/tools.md) · [Build and verification](docs/verification.md)

## Get started

1. Install the **.NET 10 Desktop Runtime** on Windows x64. For model work, install and license the CSI product you plan to use.
2. Extract the [release ZIP](https://github.com/swiftxzs/csix-mcp/releases/latest) to a permanent folder. Keep `csix.exe` alongside its DLL and runtime files.
3. Open PowerShell in the extracted folder. Check the gateway without opening a CSI application.

```powershell
.\csix\csix.exe --product csibridge --profile full --selftest
.\csix\csix.exe --product sap2000   --profile full --selftest
.\csix\csix.exe --product etabs     --profile full --selftest
```

Check `headless_mcp_handshake_ok`, `version` and `mcp_tools_registered`. The separate `available` field tells you whether the gateway found the local API. A successful handshake alone cannot verify a license or solver run.

| v2.2.0 target | Tested desktop version | Full profile | Product-specific example |
| --- | --- | ---: | --- |
| CSiBridge | 27.1 | 52 | Read a moving-load envelope at a deck cut |
| SAP2000 | 27.1 | 44 | Review modal mass participation in a frame |
| ETABS | 22.7 | 45 | Compare story elevations and drift results |

[Configure Codex, Claude Code, Claude Desktop or Antigravity](docs/setup.md) with a separate server name for each product. For terminal use, run `.\csix\csix.exe --product etabs cli list` to see the available commands.

## Showcase

These examples use existing results. Start by asking the client to attach to the intended model, show its path and units, and stop if either is unexpected. The animated drawings above are illustrations. The numbers below come from earlier temporary-model runs.

### CSiBridge · Find the moving-load envelope

> List the cuts on BOBJ1. For cut 8, show both MOVE1 envelope rows with their step types and M3 values. Keep the model unchanged.

Use `get_bridge_super_cut_results` with `kind="locations"` to check the one-based cut index. Then request forces with these arguments.

```json
{"bridge_name":"BOBJ1","kind":"forces","cut_index":8,"cases":["MOVE1"]}
```

On a 24 m concrete box girder, cut 8 returned **0.00 kN·m** for the minimum M3 and **5,446.52 kN·m** for the maximum. These are section results for that cut, not a bridge-wide maximum.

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

The gateway uses local COM automation for all three products. CSiBridge 27 also supports an [optional .NET 8 plugin](docs/verification.md#csibridge-plugin) over an authenticated local named pipe. Your MCP client controls which tool results it sends to its model provider.

## License and credits

[MIT](LICENSE). Adapted from [rclab-auth/csi-mcp](https://github.com/rclab-auth/csi-mcp) by Vassilis K. Papanikolaou (AUTh). [bimwright/rvt-mcp](https://github.com/bimwright/rvt-mcp) inspired the gateway architecture, activity notifications, safety controls and ToolBaker.

Unofficial project. Computers and Structures, Inc. (CSI) owns the CSiBridge, SAP2000 and ETABS trademarks and does not endorse or support this project. The distribution excludes proprietary CSI libraries and help files.
