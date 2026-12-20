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
gh attestation verify csix-v2.4.0-win-x64.zip --repo swiftxzs/csix-mcp --predicate-type https://github.com/swiftxzs/csix-mcp/release-verification/v1
```

The statement covers the archive digest, ZIP integrity, the four DLL versions and commit, and installer and plugin registration checks in isolated profiles. The [audit](guide-audit.md) lists the remaining limits.

## Live checks for this release

The v2.4.0 inspection fixture created a frame, a triangular area and an isolated joint. All three products returned the expected two components and one isolated joint. The static fixture included a 20 kN compressive load on a 3 m member. The benchmark checks member axial force against −20 kN and vertical displacement against −60/(EA) metres using the model’s section area and elastic modulus. The displacement tolerance is 0.01% and the member force tolerance is 0.00001 kN.

The v2.4.0 checks used fresh application instances and temporary models. All three products passed save and reopen, preflight, snapshot comparison, static analysis, load modification and reanalysis. For a 3 m cantilever, a 10 kN lateral force gave base FX of -10 kN and MY of -30 kN·m. At 25 kN the expected reactions were -25 kN and -75 kN·m. All four comparisons passed with an absolute tolerance of 0.00001 in the respective units.

| Application | Additional checks passed |
| --- | --- |
| CSiBridge 27.1.0 | P-Delta, eigenmodes, response spectrum, moving load, steel I and U design, plugin via test host |
| SAP2000 27.1.0 | P-Delta, eigenmodes, response spectrum |
| ETABS 22.7.0 | P-Delta, eigenmodes, response spectrum |

On the 24 m staged steel I bridge, all ten analysis cases finished. With two deck segments the model had eight cuts. Cut 4 returned a MOVE1 M3 envelope of 0 to 5446.31 kN·m.

**Reopening an ETABS model.** In a new ETABS 22 process, a 25 kN load on the reopened test model produced -1905 kN·m instead of -75 kN·m even though the display units were correct. The gateway now initializes a blank model in the selected units before a confirmed open in a gateway-started, unsaved ETABS session. Attached sessions are excluded. The repeat test verified the 3 m height before changing the load and obtained -75 kN·m. Check a known dimension and reference reaction on your own models.

**Known warning.** Tracing located the CSI `test.Y_` warning during model reopen. Saving solved results before reopening eliminated it in the SAP2000 and CSiBridge fixtures. ETABS logged it on reopen in earlier tests. In the v2.4.0 cold reopen check the file was absent immediately before and after opening. Its subsequent geometry, case status and force and moment checks passed. The underlying CSI file behavior remains unresolved.

See [in-process plugins](#in-process-plugins) for the native menu test scope.

## Live solver regression tests

The commands below launch CSI applications. Run them only on Windows with the matching CSI products installed and licensed. Each command launches a new hidden application through MCP, creates a temporary 3 m cantilever, saves and reopens it, and runs two static analyses. The second run unlocks the model and replaces the load. The test checks the base force and moment, repeat queries without filters, and the force envelope. It requests shutdown of its own instance and removes the temporary model after disconnection.

```powershell
foreach ($product in 'csibridge','sap2000','etabs') {
    dotnet run --project RegressionTests -c Release -- --inspection $product
}
dotnet run --project RegressionTests -c Release -- --live csibridge
dotnet run --project RegressionTests -c Release -- --live sap2000
dotnet run --project RegressionTests -c Release -- --live etabs
```

For `get_results` and `summarize_results`, pass `cases` or `combos` to select output temporarily. Omitting both or supplying empty lists preserves the current CSI selection.

The advanced suite applies a horizontal force and axial compression, runs a P-delta case, extracts eigenmodes and runs a uniform response spectrum. ETABS uses a one-story grid and a mass source that includes additional point masses. Run these from the repository root.

```powershell
dotnet run --project RegressionTests -c Release -- --advanced csibridge
dotnet run --project RegressionTests -c Release -- --advanced sap2000
dotnet run --project RegressionTests -c Release -- --advanced etabs
dotnet run --project RegressionTests -c Release -- --bridge csibridge
dotnet run --project RegressionTests -c Release -- --design csibridge
dotnet run --project RegressionTests -c Release -- --design-full csibridge
dotnet run --project RegressionTests -c Release -- --design-slab csibridge
dotnet run --project RegressionTests -c Release -- --design-steel csibridge
dotnet run --project RegressionTests -c Release -- --audit-steel csibridge
dotnet run --project RegressionTests -c Release -- --design-u csibridge
dotnet run --project RegressionTests -c Release -- --design-precast csibridge
dotnet run --project RegressionTests -c Release -- --design-tee csibridge
dotnet run --project RegressionTests -c Release -- --design-flexure csibridge
dotnet run --project RegressionTests -c Release -- --design-shear csibridge
dotnet build PluginTests -c Release
dotnet run --project RegressionTests -c Release -- --plugin csibridge
```

The bridge suite builds a 24 m concrete box girder, generates default requests, solves the model, and checks a moving-load cut envelope. The design suites then close the model and use CSiBridge's documented `/B P /C` switches to run superstructure design and exit. They reopen the model and check request completion and result tables. `--design` isolates service stress on the temporary model. `--design-full` keeps the strength requests and allows 30 minutes. `--design-slab` uses a 12 m concrete flat slab with the default strength and service requests and allows five minutes for design. These checks verify execution and data retrieval. They cannot establish design adequacy.

`--audit-steel` deliberately omits staged cases and requires a warning and failed Mdnc audit. The separate flexure and shear runs retain only the selected box request. Set `CSIX_DESIGN_TIMEOUT_SEC` to 1–86400 to override the native batch deadline. The harness reports PID, request names, elapsed time, CPU and window title every 15 seconds. Ctrl+C during the batch or a timeout stops the launched design process tree. These controls apply only to disposable tests.

To repeat the numerical regression on the same CSiBridge 27.1.0 fixture, set `$env:CSIX_EXPECTED_M3 = '5446.3059'` and `$env:CSIX_EXPECTED_MRPOS = '14241.81'` before `--design-steel`. The checks use the MOVE1 cut envelope (absolute tolerance 0.1) and the first positive flexure table row (0.05) in the fixture’s kN and m units. These are prior solver outputs for comparison, not independent capacity calculations.

The 24 m composite steel I-girder (`--design-steel csibridge`, with `generate_nllc: true`) completed both `Strength` and `Service` requests with status 4 and populated all 11 AASHTO LRFD 2020 steel composite result tables. The steel U fixture returned nine tables and both requests completed. In earlier runs the 12 m flat slab completed all three requests (flexure, shear and service stress) and returned six design status rows, two flexure rows, four shear result rows and sixteen stress rows. The earlier service-stress box-girder fixture returned 16 status rows and 384 stress rows. Window-title tracing on the concrete tee-beam and full concrete-box strength fixtures confirmed CSiBridge's native AASHTO LRFD 2020 flexure processor was actively computing rather than blocked on a modal dialog. See the [bridge design limitations](../README.md#csibridge-design-limitations) for the scope of each check. The harness requires status 4 for every request and nonempty result tables.

The plugin integration test calls the real plugin entry point in a separate .NET 8 Windows Forms host. It passes a live CSiBridge model to the plugin and runs the static test over its named pipe. Test menu registration and native loading separately using the steps below.

Starting with v2.3.0, `run_analysis` requires `confirm_execution:true`. It fails if a requested or enabled case is absent or unfinished. Follow with [reaction verification](engineering.md#verify-a-result).

After solving a modal case, call `modal_summary` with `{"cases":["Modal"]}` using your case name. Each row gives the mode count, first period in seconds, first frequency in Hz and final cumulative translational mass ratios as fractions. The tool uses `Results.ModalParticipatingMassRatios` from the installed CSI API help. Check the model mass source and restraints if the solver reports no free mass.

## Timeouts and safe retries

- `--tool-timeout-sec` defaults to 300 seconds for MCP and CLI tools. Zero disables the tool deadline. Each CHM extraction also has a 120-second limit.
- Expired queued work is skipped. The gateway requests cancellation of active Windows COM calls and disconnects stalled pipes. CSI may finish a request it already received. Check the model before retrying a timed-out change.
- For a mutating MCP `tools/call`, supply a unique string `operation_id` in `arguments`. Reuse it only for the same request. Concurrent duplicates return `DUPLICATE_OPERATION`. The server remembers the last 500 completed outcomes, including errors, per process. A restart clears this history. Batch steps share the outer deadline. Use the ID on the outer call.
- Recent ledger queries read backward from the end of the JSONL file. Integrity verification still scans the complete file.

## In-process plugins

The [installer](setup.md#plugin-registration) registers the bundled plugins by default. If you extracted the v2.4.0 ZIP, skip the build commands. For source builds, use the gateway and plugins from the same checkout. Each plugin requires the .NET 8 Windows Desktop targeting pack and its matching local CSI API library.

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

The native smoke checks used the installed v2.3.1 plugin binaries and the v2.3.2 gateway. In each application, the Tools menu opened the host and PID-specific attachment returned the expected temporary model, units and `in-process-pipe`. ETABS reported the `.$et` working path on attachment. After comparing manual registration with installer output, we verified that ETABS retained the corrected registration on restart. The plugin then reported the reopened `.edb` file. The separate `--plugin csibridge` harness exercises the plugin entry point outside the native menu.

### CSiBridge plugin

For a native smoke test, use a new, empty CSiBridge session. Pass the PID from the MCP Host window to `connect` in attach mode and verify both PID and transport before editing. In a temporary kN-m model, fix the base of a 3 m vertical frame and apply 10 kN along global X at the top. Save and solve the case. Check `get_results` with `function="base_react"` for FX of −10 kN and ParamMy of −30 kN·m. Disconnect and close the host window to verify the plugin completion callback.
