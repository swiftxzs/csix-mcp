# Connect an MCP client

[Back to the README](../README.md) · [Tool directory](tools.md)

These examples assume you extracted the Windows ZIP to `C:\Tools\csix-mcp`. Replace the executable path everywhere if you chose another folder. Each entry starts a separate stdio server using the same executable. Keep only the products you use.

## Automatic setup

Save your work and close the clients and CSI applications you want to update. Open PowerShell in the extracted folder and run the preview, then the installation command.

```powershell
.\install.ps1 -Client codex,claude-code -Product all -Profile full -WhatIf
.\install.ps1 -Client codex,claude-code -Product all -Profile full
```

| Option | Meaning |
| --- | --- |
| `-Client` | Choose `codex`, `claude-code`, `claude` (Claude Desktop), `antigravity`, `cursor`, or `vscode`. Separate multiple choices with commas. |
| `-Product` | Choose `csibridge` (default), `sap2000`, `etabs`, a comma-separated list or `all`. |
| `-Profile` | Defaults to `minimal`. See the [profile table](#choose-a-profile). |
| `-ReadOnly` | Remove tools marked as write-capable. Include this switch each time you reinstall if you want to keep that restriction. |
| `-NoToast` | Hide activity notifications. |
| `-BridgeLongRun` | Increase CSiBridge deadlines for long batch jobs. See [long-running designs](#long-running-csibridge-designs). |
| `-SkipPlugins` | Configure the clients without changing CSI plugin registrations. Existing registrations remain in place. |
| `-Unified` | Configure a single `csi-all` server (`--product all`) instead of separate per-product entries, cutting duplicate schemas and running processes. |
| `-PruneOldVersions` | Remove older `v*` sibling folders that are not referenced by any client config, CSI plugin settings or running `csix.exe`. Honors `-WhatIf`. |
| `-WhatIf` | Preview target paths and products without writing any files. |

The installer updates the command and argument list for each selected product. It reuses existing `csi-` or `csix-` entries and leaves other products alone. If both names exist for one product, consolidate them before installing. Existing Codex settings such as `enabled = false` are preserved. The examples assume standard user configuration paths. For custom client homes or project-specific settings, use the manual entries below.

**If setup fails.** The installer prepares all selected client configurations before writing. A write failure triggers rollback in reverse order for client and plugin files, including removal of newly created files. If a file changed externally or its CSI application opened, the installer leaves it alone and reports the skipped recovery. Check the warning and backup before retrying. This recovery runs on caught write errors and cannot cover power loss or forced termination.

**Undo an update.** Before replacing an existing configuration, the installer saves its previous contents beside it with the suffix `.csix.bak`. Keep that file private. To roll back, close the client, review any later edits and restore the relevant entries from the backup. For a fresh installation, remove only the new server entries. Restart the client after any change.

## Long-running CSiBridge designs

For the [batch workflow](verification.md#batched-superstructure-design), use the analysis or full profile. Preview the change first. This example updates client entries only.

```powershell
.\install.ps1 -Client codex,claude-code -Product csibridge -Profile analysis -BridgeLongRun -SkipPlugins -WhatIf
.\install.ps1 -Client codex,claude-code -Product csibridge -Profile analysis -BridgeLongRun -SkipPlugins
```

| Limit | Standard | Long run | What it covers |
| --- | ---: | ---: | --- |
| Codex startup | 30 s | 30 s | Server startup only |
| Client | 600 s | 2,100 s | Codex `tool_timeout_sec` or Antigravity `timeoutSeconds`, including time for the response |
| Gateway | 300 s | 1,800 s | Each tool call on this server, including preparation, all batches and verification |
| Native design | 300 s | 300 s | One batch, adjustable with `batch_timeout_sec` from 1 to 3,600 |

For manual setup, set the CSiBridge server argument pair to `"--tool-timeout-sec", "1800"` and allow the client more than 1,800 seconds. The installer cannot determine Claude's client limit. Check it separately. A gateway value of zero disables its deadline. A longer per-batch limit does not extend the gateway deadline.

On upgrade, `-BridgeLongRun` treats 300 and 600 seconds in the respective settings as installer defaults, even if entered manually. It preserves other deadline values and existing CSiBridge arguments, including read-only restrictions. An explicit `-Profile` replaces the previous profile. Use the switch again on reinstall. Ordinary installation rebuilds the argument list. If a custom Codex argument array uses syntax outside the installer?s JSON-compatible TOML format, edit the deadlines manually.

Restart the client and run `configuration_doctor`. Compare the active gateway deadline with the registration for your client. Resolve warnings about shorter client limits. An unknown limit means the doctor could not determine it. During a run, stderr and the job's `progress.log` show batch progress, total elapsed time and remaining gateway time. Foreground runs warn if the next native limit could consume the remaining gateway time or if measured design and verification cycles predict an overrun.

## Plugin registration

Run these commands from an extracted release. The doctor reads the current Windows user’s Codex and Claude Code registrations for all three products plus any configured Claude Desktop, Antigravity, Cursor, or VS Code entries. It reports the configured profiles, matching versions, visible plugin entries and running gateway PIDs. It cannot confirm project overrides, native menu loading or an existing chat’s connection. A client you do not use can appear as missing.

```powershell
.\csix\csix.exe --product sap2000 cli configuration_doctor
# After closing CSI, preview a plugin-only repair
.\install.ps1 -PluginsOnly -Product all -WhatIf
.\install.ps1 -PluginsOnly -Product all
```

Add `-UnhidePlugins` to explicitly restore visibility. Plugin-only mode leaves MCP client settings untouched. Run the doctor again after the next application shutdown. In live tests, hidden ETABS 22 sessions could discard the entry and SAP2000 27 could reset the discovery flag. Version 2.4.1 moves registration recovery from the test harness into the gateway for [hidden sessions it starts and closes](verification.md#live-checks-for-this-release). The installer does not keep a background process running to rewrite preferences.

ETABS 22 uses plugin record version 1. SAP2000 27 and CSiBridge 27 use version 2. If an older installation lost the ETABS menu item after restart, rerun setup while ETABS is closed.

The installer registers the selected products once per Windows user, even if you configure multiple clients. It updates the DLL path for an existing csix entry, preserves its menu label and other plugins, and skips unchanged files. It does not launch CSI, run a plugin or dismiss any application warnings.

| Application | Settings file under `%LOCALAPPDATA%\Computers and Structures` |
| --- | --- |
| CSiBridge 27 | `CSiBridge 27\CSiBridgev27.settings` |
| SAP2000 27 | `SAP2000 27\SAP2000v27.settings` |
| ETABS 22 | `ETABS 22\ETABSv22.settings` |

**If a plugin is skipped**, read the installer message. Missing settings usually mean that the application has never been opened under this Windows account. After its first normal use, close it and rerun the same installer command. Running applications, missing DLLs, conflicting entries and unsupported settings formats also prevent registration. COM remains available. See [manual registration](verification.md#in-process-plugins) if needed.

**To undo registration**, remove the csix entry through the application's Add/Show Plugins menu. To restore an earlier path instead, close the application and review its `.settings.csix.bak` backup before restoring. The backup contains the entire previous settings file and may include private settings. Restoring it also rolls back subsequent changes. Keep it private.

## Manual client setup

Merge the examples below with your settings if you prefer to edit them yourself. Skip this step if you used the installer.

## Codex

In `%USERPROFILE%\.codex\config.toml`, add or replace these sections.

```toml
[mcp_servers.csi-csibridge]
command = 'C:\Tools\csix-mcp\csix\csix.exe'
args = ["--product", "csibridge", "--profile", "full", "--tool-timeout-sec", "300"]
startup_timeout_sec = 30
tool_timeout_sec = 600

[mcp_servers.csi-sap2000]
command = 'C:\Tools\csix-mcp\csix\csix.exe'
args = ["--product", "sap2000", "--profile", "full", "--tool-timeout-sec", "300"]
startup_timeout_sec = 30
tool_timeout_sec = 600

[mcp_servers.csi-etabs]
command = 'C:\Tools\csix-mcp\csix\csix.exe'
args = ["--product", "etabs", "--profile", "full", "--tool-timeout-sec", "300"]
startup_timeout_sec = 30
tool_timeout_sec = 600
```

Run `codex mcp list` and check that all three entries are enabled and point to the extracted executable.

## Claude Code

The installer writes user-level settings to `%USERPROFILE%\.claude.json`. For a project, merge the following `mcpServers` entries into `.mcp.json`. Keep machine-specific paths out of shared project files.

```json
{
  "mcpServers": {
    "csi-csibridge": {
      "command": "C:\\Tools\\csix-mcp\\csix\\csix.exe",
      "args": ["--product", "csibridge", "--profile", "full", "--tool-timeout-sec", "300"]
    },
    "csi-sap2000": {
      "command": "C:\\Tools\\csix-mcp\\csix\\csix.exe",
      "args": ["--product", "sap2000", "--profile", "full", "--tool-timeout-sec", "300"]
    },
    "csi-etabs": {
      "command": "C:\\Tools\\csix-mcp\\csix\\csix.exe",
      "args": ["--product", "etabs", "--profile", "full", "--tool-timeout-sec", "300"]
    }
  }
}
```

## Claude Desktop, Antigravity, Cursor, and VS Code

Claude Desktop, Antigravity, and Cursor use the same `mcpServers` JSON layout as Claude Code. VS Code uses `"servers"` with `"type": "stdio"`.

| Client | Windows path | Top-level JSON key |
| --- | --- | --- |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` | `mcpServers` |
| Antigravity | `%USERPROFILE%\.gemini\config\mcp_config.json` | `mcpServers` |
| Cursor | `%USERPROFILE%\.cursor\mcp.json` | `mcpServers` |
| VS Code | `%APPDATA%\Code\User\mcp.json` | `servers` |

You can preview and configure any of these with the installer (remove `-WhatIf` to apply). The installer names entries `csix-<product>` (or `csix-all` with `-Unified`):

```powershell
.\install.ps1 -Client cursor,vscode -Product all -Profile compact -Unified -WhatIf
.\install.ps1 -Client antigravity,claude -Product all -Profile full -WhatIf
```

## Choose a profile

| `--profile` | Scope |
| --- | --- |
| `minimal` | Read-only connection, model context, tables, results and API lookup |
| `compact` | Low-token daily-driver set (18 tools): connect, profile, audit, tables, results, `review_model`, `render_frame_view`, `run_analysis`, `save_model` and `call_api` |
| `modeling` | Model editing, checkpoints and change review |
| `analysis` | Analysis, design and result retrieval. CSiBridge also includes `save_model` and [bridge job management](verification.md#bridge-job-recovery). |
| `results` | Results, tables, reports and model inspection |
| `advanced` | Reflection, argument inspection, table editing, checkpoints and batches |
| `full` | All tools available for the selected product |

The `minimal` and `results` profiles enforce read-only model access. Use [host risk limits](engineering.md#permissions-and-recovery) for finer control. Append `"--read-only"` to the argument array to restrict mutations. Append `"--no-toast"` to hide desktop activity notifications. The gateway deadline defaults to 300 seconds. Give the client a longer timeout so it can receive the gateway's error response.

## Verify without starting CSI

From the extracted folder, run the [three self-tests](../README.md#get-started). After restarting the client, inspect its tool list for `modal_summary` in each full-profile server. Check `bridge_summary` on CSiBridge and `stories` on ETABS. An old tool list usually means a stale client session, a second registration or a different executable path.

## Use the command line

```powershell
.\csix\csix.exe --product sap2000 --profile full cli list
.\csix\csix.exe --product etabs --profile results cli list
```

`cli list` prints names, toolsets, access flags and descriptions. A model command such as `cli stories` can attach to a running application. For a sequence requiring the same connection, use a persistent MCP session. See the [CLI command examples](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/blob/main/CSiBridge.Mcp/SKILL.md).
