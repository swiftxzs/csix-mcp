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
| `-Client` | Choose `codex`, `claude-code`, `claude` (Claude Desktop) or `antigravity`. Separate multiple choices with commas. |
| `-Product` | Choose `csibridge` (default), `sap2000`, `etabs`, a comma-separated list or `all`. |
| `-Profile` | Defaults to `minimal`. See the [profile table](#choose-a-profile). |
| `-ReadOnly` | Remove tools marked as write-capable. Include this switch each time you reinstall if you want to keep that restriction. |
| `-NoToast` | Hide activity notifications. |
| `-SkipPlugins` | Configure the clients without changing CSI plugin registrations. Existing registrations remain in place. |
| `-WhatIf` | Preview target paths and products without writing any files. |

The installer updates the command and argument list for each selected product. It reuses existing `csi-` or `csix-` entries and leaves other products alone. If both names exist for one product, consolidate them before installing. Existing Codex settings such as `enabled = false` are preserved. The examples assume standard user configuration paths. For custom client homes or project-specific settings, use the manual entries below.

**If setup fails.** The installer prepares all selected client configurations before writing. A write failure triggers rollback in reverse order for client and plugin files, including removal of newly created files. If a file changed externally or its CSI application opened, the installer leaves it alone and reports the skipped recovery. Check the warning and backup before retrying. This recovery runs on caught write errors and cannot cover power loss or forced termination.

**Undo an update.** Before replacing an existing configuration, the installer saves its previous contents beside it with the suffix `.csix.bak`. Keep that file private. To roll back, close the client, review any later edits and restore the relevant entries from the backup. For a fresh installation, remove only the new server entries. Restart the client after any change.

## Plugin registration

Run these commands from an extracted release. The doctor reads the current Windows user’s Codex and Claude Code registrations for all three products. It reports the configured profiles, matching versions, visible plugin entries and running gateway PIDs. It cannot confirm project overrides, native menu loading or an existing chat’s connection. A client you do not use can appear as missing.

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

## Claude Desktop and Antigravity

Use the same JSON entries in the client configuration file.

| Client | Windows path |
| --- | --- |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` |
| Antigravity | `%USERPROFILE%\.gemini\config\mcp_config.json` |

For these two clients, you can also preview the installer from the extracted folder. Remove `-WhatIf` to apply the changes. The installer names the entries `csix-<product>`, so use either the installer or the manual examples.

```powershell
foreach ($product in 'csibridge','sap2000','etabs') {
    .\install.ps1 -Client antigravity,claude -Product $product -Profile full -WhatIf
}
```

## Choose a profile

| `--profile` | Scope |
| --- | --- |
| `minimal` | Read-only connection, model context, tables, results and API lookup |
| `modeling` | Model editing, checkpoints and change review |
| `analysis` | Analysis, design and result retrieval |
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

`cli list` prints names, toolsets, access flags and descriptions. A model command such as `cli stories` can attach to a running application. For a sequence requiring the same connection, use a persistent MCP session. See the [CLI command examples](https://github.com/swiftxzs/csix-mcp/blob/main/CSiBridge.Mcp/SKILL.md).
