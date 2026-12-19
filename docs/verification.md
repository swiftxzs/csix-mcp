# Build and verify csix-mcp

[Back to the README](../README.md) · [Client setup](setup.md)

Use the .NET 10 SDK on Windows x64. The gateway and headless regression checks can run without a CSI installation. Skip the optional plugin build if you do not have CSiBridge 27.

```powershell
git clone https://github.com/swiftxzs/csix-mcp.git
cd csix-mcp

dotnet build CSiBridge.Mcp\CSiBridge.Mcp.csproj -c Release
# Optional plugin build requires the CSiBridge 27 API and .NET 8 targeting pack
dotnet build CSiBridge.Plugin\CSiBridge.Plugin.csproj -c Release
dotnet run --project RegressionTests -c Release

# Verify any installed CSI product (headless MCP handshake + COM reflection + CHM index)
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product csibridge --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product sap2000   --selftest
.\CSiBridge.Mcp\bin\Release\net10.0-windows\csix.exe --product etabs     --selftest
```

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

The 24 m service-stress test completed. The full strength run timed out during shear, and the reduced-section rerun was stopped before completion. Full strength verification remains open.

The plugin integration test calls the real plugin entry point in a separate .NET 8 Windows Forms host. It passes a live CSiBridge model to the plugin and runs the static test over its named pipe. Test menu registration and native loading separately using the steps below.

When you specify `cases` in `run_analysis`, check `requested_cases_finished` before reading results. CSI can return success even if a case never starts. `incomplete_requested_cases` lists any missing or unfinished cases, including when you use compact output.

After solving a modal case, call `modal_summary` with `{"cases":["Modal"]}` using your case name. Each row gives the mode count, first period in seconds, first frequency in Hz and final cumulative translational mass ratios as fractions. The tool uses `Results.ModalParticipatingMassRatios` from the installed CSI API help. Check the model mass source and restraints if the solver reports no free mass.

## Timeouts and safe retries

- `--tool-timeout-sec` defaults to 300 seconds for MCP and CLI tools. Zero disables the tool deadline. Each CHM extraction also has a 120-second limit.
- Expired queued work is skipped. The gateway requests cancellation of active Windows COM calls and disconnects stalled pipes. CSI may finish a request it already received. Check the model before retrying a timed-out change.
- For a mutating MCP `tools/call`, supply a unique string `operation_id` in `arguments`. Reuse it only for the same request. Concurrent duplicates return `DUPLICATE_OPERATION`. The server remembers the last 500 completed outcomes, including errors, per process. A restart clears this history. Batch steps share the outer deadline. Use the ID on the outer call.
- Recent ledger queries read backward from the end of the JSONL file. Integrity verification still scans the complete file.

## CSiBridge plugin
1. Build the plugin against the installed CSiBridge API. For CSiBridge 27 the plugin targets .NET 8, while the gateway runs on .NET 10.
2. In **CSiBridge**, open **Advanced → Tools → Add/Show Plug Ins** and add `CSiBridge.Plugin\bin\Release\net8.0-windows\CSiBridge.Plugin.dll`.
3. Launch the plugin from **Advanced → Tools**. Check that the gateway reports `transport: "in-process-pipe"` after attaching. SAP2000 and ETABS use COM.

For a native smoke test, use a new, empty CSiBridge session. Pass the PID from the MCP Host window to `connect` in attach mode and verify both PID and transport before editing. In a temporary kN-m model, fix the base of a 3 m vertical frame and apply 10 kN along global X at the top. Save and solve the case. Check `get_results` with `function="base_react"` for FX of −10 kN and ParamMy of −30 kN·m. Disconnect and close the host window to verify the plugin completion callback.
