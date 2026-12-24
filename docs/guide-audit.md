# v2.2.2 source audit and v2.3.1 coverage

[README](../README.md) · [Workflow examples](engineering.md) · [Offline checks](verification.md)

Baseline [4d726e9](https://github.com/swiftxzs/etabs-sap2000-csibridge-mcp/tree/4d726e947198a1b90e793586b67aa5d0a8feb882) matches the remote v2.2.2 tag. This review follows the December 2026 CSiBridge MCP optimization guide. It covers CSiBridge, SAP2000 and ETABS. The v2.3.0 audit was offline. See the [v2.3.1 live checks](verification.md#live-checks-for-this-release) for follow-up results.

## Findings by proposed issue

| Guide issue | v2.2.2 evidence | Change or remaining boundary |
| --- | --- | --- |
| 1, 17 · Capabilities and versions | `CsiBridgeCom.FindMethod` resolves installed signatures. `call_api` checked prefixes. | `Capabilities.txt` and `Engineering.cs` use exact product, interface and method entries. Unlisted methods are blocked. `inspect_api` reports library version, arguments, risk and return type. Entries are a policy inventory, not runtime certification. |
| 2 · COM lifetime | `StaExecutor` owns a dedicated STA. `Disconnect` releases model and program. `Dispose` queues helper release with a bounded wait. | Bounded queue, occupancy and duration telemetry. Temporary COM wrappers remain subject to runtime lifetime management. No attempt to kill a hung host. |
| 3, 19 · Interfaces | CLI directly invoked handlers. Python files are test harnesses. | CLI uses `McpServer.HandleToolsCallAsync` with the same validation, deadlines, error handling and output limits as MCP. CLI auto-attach is still a convenience. There is no separate Python server to migrate. |
| 4, 15 · Retries and states | Cached outcomes used only tool and ID. A different request could appear successful. | Digest checks, one active mutation, bounded replay and running, completed, failed or uncertain timeout states. No distributed lock or durable exactly-once guarantee. |
| 5 · Plugin transport | Persistent pipe, SID ACL, random token and correlation existed. Input limit followed allocation. | `PipeFrames` bounds requests at 2 MiB and responses at 64 MiB during reads. Same-user client and server PID checks, required 1.0 envelope on new hosts, eight-hour token rotation and 4,096 recent IDs. One connected client per plugin. Reconnect after expiry. Local same-user software remains trusted. |
| 6 · Preflight | Some unavailable bridge reads were interpreted as empty. Other products attempted bridge calls. | Product gating, checked status dimensions, saved file, units, cases, combinations, design code probes and pending changes. Unavailable codes remain unknown. |
| 7 · State verification | Optional snapshots compared names and counts. Writes did not consistently check pins or record outcomes. | `Engineering.Execute` checks the target, captures observations and supports assertions. Snapshots include materials and frame sections. Table merge keys and import errors are checked. Checkpoints are scoped to their source model. No promise of atomic rollback or detection of every property change. |
| 8 · Reference models | Live cantilever, nonlinear, modal, spectral and bridge scenarios were opt-in. | `RegressionTests/EngineeringChecks.cs` exercises two independent beam equilibrium examples and a synthetic reaction contract. The guide’s ten independently validated bridge models, including curved, staged and moving-load designs, require external reference data and licensed validation. |
| 9 · Results | Provenance omitted analysis revision and query context. Mismatched columns could disappear. | Selection and revision metadata, strict shape and finite checks, selected-case completion, `verify_analysis` with unit-aware project references. No solver-log parser or universal pass criteria. |
| 10 · Errors | Taxonomy already existed. Some errors exposed paths. | Safer error payloads, verification and case failures, structured partial step results. Successful model queries and local audit files intentionally contain paths. |
| 11 · Bulk context | Bridge context and batch handlers existed. | `get_model_context` adds shared counts, full inventories and unavailable sections. Batch handles bounded table and result requests. |
| 12, 14 · Delivery | First page could spill to CSV even with a cursor. CLI output skipped MCP limits. | Explicit zero offset, next offset and truncation metadata, summary and full modes on key tools, six profiles. CSI still materializes tables before paging. |
| 13 · Caching | Documentation cache, class paths and session table schemas existed. | Table keys include model, units and revision. Failed mutations advance revisions. Structural results are always re-read. |
| 16 · ToolBaker | Steps resolved during execution. A late invalid step could follow a real write. | Prevalidate up to 100 steps, preview, bind product, validate parameters and restrict resume. Dynamic model conditions are checked at execution. |
| 18 · Performance | `--benchmark` measured one live method. | Headless regression measures JSON and ping percentiles and allocations. Real transport, cold start and solver comparisons remain unmeasured. |
| 20 · Releases | Windows CI, manual packaging with local SDKs and a SHA-256 file. | CI checks offline contracts. Release workflow verifies the uploaded ZIP and signs a verification statement via GitHub OIDC. This covers the published digest and package checks only. Authenticode and hosted compilation against proprietary SDKs remain outside this workflow. |

## Follow-up audit

These fixes ship in v2.3.1. The offline regression suite uses controlled failures to exercise the safety checks.

| Finding | Change and offline evidence |
| --- | --- |
| A preflight refusal was counted as success. Failed reads could be followed by writes. | Batch and ToolBaker use the same step runner. A failed preflight keeps its warnings and stops the workflow. A failed prerequisite stops later writes even when continuation is enabled. Independent reads still report partial results. Resume cannot skip a preflight, verification or target selection. |
| A pin could be lost after a save, and target reporting ignored the process ID. | Preflight, model changes and checkpoints check the pin. A target selected with `verify:false` must be verified before a write. An explicit target mismatch disconnects the rejected application. The tests simulate a different PID and model path. |
| A snapshot could compare two different sessions at one path and count failed reads as unchanged. | A session identifier changes on disconnect or model replacement. Snapshot capture rejects inconsistent reads, and a failed refresh invalidates the old baseline. Tests invalidate a same-path snapshot. External changes invisible to CSI still require manual review. |
| Analysis cleared every run flag and trusted setter success. | The gateway updates only differing flags and checks the selected set before execution. The fake application can ignore a requested change. The regression then requires zero calls to the simulated solver. A partial failure can leave modified flags. Inspect them before retrying. |
| Malformed reference data could change the output selection. Extra case rows and numeric strings could pass. | Validate case names, units, finite targets and tolerances before selecting output. Require exactly the requested case set. Treat `MY` and `ParamMy` as aliases and reject ambiguous rows. Successful comparisons expose actual values, targets, absolute errors and tolerances. |

Run `dotnet run --project RegressionTests -c Release` without arguments to reproduce the checks. The fixtures implement the gateway's reflection contracts in memory. These checks provide no native solver or structural design evidence.

## Compatibility inventory

| Product | API file version inspected offline | Registry entries |
| --- | --- | ---: |
| CSiBridge 27 | CSiBridge1 2.15.0.0 | 3,672 |
| SAP2000 27 | SAP2000v1 2.15.0.0 | 2,082 |
| ETABS 22 | ETABSv1 2.10.0.0 | 1,221 |

The inventory comes from public instance methods reachable from `cSapModel`, including inherited interfaces, excluding property accessors. The classifications were seeded from method families with overrides for file, table, lifecycle, bridge and execution paths. They have not each been independently exercised. Review new signatures and behavior before extending the allowlist. `ProductConfig` holds differences in namespaces, documentation, paths, result aliases and design entry points. ETABS supports grid inputs on `new_blank_model`. No evidence was available for certifying CSiBridge 23–26. The existing .NET 10 gateway, .NET 8 plugins, System.Text.Json, untrimmed reflection and dependency-free test runner remain in place.

## Tool and execution map

The [directory](tools.md) covers all tool names. These groups identify their implementations and underlying operations.

| Handler location | Underlying work |
| --- | --- |
| `CsiBridgeTools` lifecycle | `Connect`, `Disconnect`, `Status`, `File.OpenFile`, `InitializeNewModel`, `File.NewBlank` or ETABS `NewGridOnly`, `File.Save`, `SetPresentUnits`, `SetModelIsLocked` |
| Bridge and stories | `BridgeModeler_1` definitions, layout and updates, default load requests, `BridgeDesign` codes, `Story.GetStories_2` |
| Loads, analysis and design | `LoadPatterns`, `LoadCases`, `Analyze.GetRunCaseFlag`, `SetRunCaseFlag`, `RunAnalysis`, `GetCaseStatus`, product design start methods and available tables |
| Tables | `DatabaseTables` list, schema, display, edit, apply and cancel calls |
| Results | `Results.Setup`, `Results.*`, modal mass, `BridgeAdvancedSuper` cuts and `BridgeAdvancedSubstr` stations |
| Reflection and docs | `FindMethod`, `Bind`, `Invoke`, `CsiDocs` CHM index and manual catalog |
| `RvtStyleTools` inspection | `Status`, process discovery, `TargetSafety.SwitchTarget`, name lists, counts, design codes, pending updates, combination and bridge dependencies |
| Governance and workflows | `TargetSafety` file copies, open, reports and JSONL ledger. Batch and `ToolBaker` dispatch through the registered tool policy. |
| `Verification` | Installed reflection, product-specific name lists, `Analyze.GetCaseStatus` and `Results.BaseReact` |

## Reproducing the offline measurements

Run `dotnet run --project RegressionTests -c Release` with no extra arguments. One local Release run recorded the following milliseconds for one JSON-RPC ping plus serialization of a synthetic one-column page, 100 samples after warm-up. These are observations, not speed guarantees.

| Rows | p50 | p95 | p99 |
| ---: | ---: | ---: | ---: |
| 100 | 0.069 | 0.082 | 0.097 |
| 1,000 | 0.445 | 0.588 | 0.645 |
| 10,000 | 4.311 | 5.046 | 5.347 |

The same suite rejects duplicate fixture writes, altered ledger details, invalid dimensions, incorrect reactions, bad tokens and expired discovery files. No result here establishes structural safety. Keep separate engineering review and product-version acceptance records.
