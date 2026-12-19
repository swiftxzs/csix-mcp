# Build and verify csix-mcp

[Back to the README](../README.md) · [Client setup](setup.md)

Use the .NET 10 SDK on Windows x64. The gateway and headless regression checks can run without a CSI installation. The regression suite uses a fake model, isolated discovery files and local test pipes to check product selection, legacy CSiBridge compatibility and response handling.

```powershell
git clone https://github.com/swiftxzs/csix-mcp.git
cd csix-mcp

dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release
dotnet run --project RegressionTests -c Release

# Verify any installed CSI product (headless MCP handshake + COM reflection + CHM index)
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product csibridge --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product sap2000   --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product etabs     --selftest
```

## Release verification

Compare the ZIP against the accompanying SHA-256 file. After the release verification workflow succeeds, use GitHub CLI to check its signed statement.

```powershell
gh attestation verify csix-v2.3.1-win-x64.zip --repo swiftxzs/csix-mcp --predicate-type https://github.com/swiftxzs/csix-mcp/release-verification/v1
```

The statement covers the archive digest, ZIP integrity and expected project DLLs. The [audit](guide-audit.md) lists the remaining limits.

## Live checks for this release

The v2.3.1 checks used fresh application instances and temporary models. All three products passed save and reopen, preflight, snapshot comparison, static analysis, load modification and reanalysis. For a 3 m cantilever, a 10 kN lateral force gave base FX of -10 kN and MY of -30 kN·m. At 25 kN the expected reactions were -25 kN and -75 kN·m. All four comparisons passed with an absolute tolerance of 0.00001 in the respective units.

| Application | Additional checks passed |
| --- | --- |
| CSiBridge 27.1.0 | P-Delta, eigenmodes, response spectrum, plugin harness, moving load and service stress |
| SAP2000 27.1.0 | P-Delta, eigenmodes and response spectrum |
| ETABS 22.7.0 | P-Delta, eigenmodes and response spectrum |

On the 24 m bridge, all nine moving-load fixture cases finished. The model had 16 cuts. Cut 8 returned a MOVE1 M3 envelope of 0 to 5446.52 kN·m. The separate service-stress run completed and returned design results.

**Known warning.** The static runs logged `Cannot open file BufferFileIn::BufferFileIn(): test.Y_` before the first solver call returned. Case status and reaction checks passed. The cause remains open.

The tests exposed differences in how CSI reports unsaved models and an ETABS working filename (`test.$et`) that can change to `test.EDB` after analysis. The gateway now recognizes the corresponding saved ETABS file and handles an empty pending-change list reported with a single blank entry in CSiBridge.

The CSiBridge plugin harness exercised the entry point from a separate host with a live model. Native Tools menu activation, live SAP2000 and ETABS plugin runs and full bridge strength design were outside this release check.

## Live solver regression tests

The commands below launch CSI applications. Run them only on Windows with the matching CSI products installed and licensed. Each command launches a new hidden application through MCP, creates a temporary 3 m cantilever, saves and reopens it, and runs two static analyses. The second run unlocks the model and replaces the load. The test checks the base force and moment, repeat queries without filters, and the force envelope. It requests shutdown of its own instance and removes the temporary model after disconnection.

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

The bridge suite builds a 24 m concrete box girder, generates default requests, solves the model, and checks a moving-load cut envelope. The design suites then close the model and use CSiBridge's documented `/B P /C` switches to run superstructure design and exit. They reopen the model and check request completion and result tables. `--design` isolates service stress on the temporary model. `--design-full` keeps the strength requests and allows 30 minutes. These checks verify execution and data retrieval. They cannot establish design adequacy.

The 24 m service-stress test completed again for v2.3.1. An earlier full strength run timed out during shear, and the reduced-section rerun was stopped before completion. Full strength verification remains open.

The plugin integration test calls the real plugin entry point in a separate .NET 8 Windows Forms host. It passes a live CSiBridge model to the plugin and runs the static test over its named pipe. Test menu registration and native loading separately using the steps below.

Starting with v2.3.0, `run_analysis` requires `confirm_execution:true`. It fails if a requested or enabled case is absent or unfinished. Follow with [reaction verification](engineering.md#verify-a-result).

After solving a modal case, call `modal_summary` with `{"cases":["Modal"]}` using your case name. Each row gives the mode count, first period in seconds, first frequency in Hz and final cumulative translational mass ratios as fractions. The tool uses `Results.ModalParticipatingMassRatios` from the installed CSI API help. Check the model mass source and restraints if the solver reports no free mass.

## Timeouts and safe retries

- `--tool-timeout-sec` defaults to 300 seconds for MCP and CLI tools. Zero disables the tool deadline. Each CHM extraction also has a 120-second limit.
- Expired queued work is skipped. The gateway requests cancellation of active Windows COM calls and disconnects stalled pipes. CSI may finish a request it already received. Check the model before retrying a timed-out change.
- For a mutating MCP `tools/call`, supply a unique string `operation_id` in `arguments`. Reuse it only for the same request. Concurrent duplicates return `DUPLICATE_OPERATION`. The server remembers the last 500 completed outcomes, including errors, per process. A restart clears this history. Batch steps share the outer deadline. Use the ID on the outer call.
- Recent ledger queries read backward from the end of the JSONL file. Integrity verification still scans the complete file.

## In-process plugins

The [installer](setup.md#plugin-registration) registers the bundled plugins by default. If you extracted the v2.3.1 ZIP, skip the build commands. For source builds, use the gateway and plugins from the same checkout. Each plugin requires the .NET 8 Windows Desktop targeting pack and its matching local CSI API library.

```powershell
dotnet build CSiBridge.Mcp -c Release
dotnet build CSiBridge.Plugin -c Release
dotnet build SAP2000.Plugin -c Release
dotnet build ETABS.Plugin -c Release
```

| Target | Installation directory override | DLL to register |
| --- | --- | --- |
| CSiBridge 27 | `CSIBRIDGE_DIR` | `CSiBridge.Plugin\bin\Release\net8.0-windows\CSiBridge.Plugin.dll` |
| SAP2000 27 | `SAP2000_DIR` | `SAP2000.Plugin\bin\Release\net8.0-windows\SAP2000.Plugin.dll` |
| ETABS 22 | `ETABS_DIR` | `ETABS.Plugin\bin\Release\net8.0-windows\ETABS.Plugin.dll` |

For a custom installation, set the appropriate environment variable before building, for example `$env:SAP2000_DIR = 'D:\CSI\SAP2000 27'`. The full release packaging script requires all three SDK libraries. It excludes proprietary CSI binaries.

1. Use the installer or point your client at `csix\csix.exe` from the ZIP (source build: `CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe`) with the appropriate `--product` argument. Restart the client.
2. For manual registration only, open **Tools → Add/Show Plugins** in SAP2000 or ETABS, or **Advanced → Tools → Add/Show Plugins** in CSiBridge. Select the matching DLL in its product folder as a .NET plugin. After either installation method, launch **csix MCP** from the Tools menu when you want to activate it.
3. Leave the MCP Host window open. Call `connect` with `{"mode":"attach","pid":1234}`, replacing 1234 with the process ID shown in that window. Check the returned product, PID and model path.
4. Look for `transport: "in-process-pipe"`. If you see `out-of-proc-com`, confirm the gateway build, plugin and PID match, disconnect and attach again. A connection made before plugin startup stays on COM until you reconnect.
5. Disconnect the client and close the MCP Host window to stop the plugin. The gateway cannot close a plugin-hosted CSI session.

The SAP2000 and ETABS projects have been compiled against their installed APIs and checked offline. Their native activation and model calls have not been tested. The opt-in `--plugin csibridge` live harness above remains specific to CSiBridge.

### CSiBridge plugin

For a native smoke test, use a new, empty CSiBridge session. Pass the PID from the MCP Host window to `connect` in attach mode and verify both PID and transport before editing. In a temporary kN-m model, fix the base of a 3 m vertical frame and apply 10 kN along global X at the top. Save and solve the case. Check `get_results` with `function="base_react"` for FX of −10 kN and ParamMy of −30 kN·m. Disconnect and close the host window to verify the plugin completion callback.
