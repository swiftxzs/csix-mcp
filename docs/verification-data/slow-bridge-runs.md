# CSiBridge standalone design observations

Tests used CSiBridge 27.1.0.3731 on Windows x64 with AASHTO LRFD 2020, kN_m_C, a single full-length bridge and three enabled requests. The case counts below are distinct leaf names reached from the combination graph. Combination counts are distinct parent names. Timings describe this installation only. A timeout records the configured deadline, not the actual time the design would need.

| Run | Assignments | Referenced cases | Combinations | Observed result |
| --- | ---: | ---: | ---: | --- |
| [Full box](bridge-box-full.json) | 14 | 9 | 127 | Native process exited after 223.8 s with an unchanged BDB. No verified numerical output. |
| [Full precast I](bridge-precast-full.json) | 104 | 11 | 127 | Standalone timeout after 360.35 s. The harness stopped its process. The original six partition runs took 42.4 to 88.5 s each. |
| Full tee | 14 | 8 | 127 | Earlier test interrupted before a terminal reference record. Duration unknown. |
| [Reduced tee, size 4](bridge-tee-s4.json) | 14 | 7 | 65 | Standalone process still active at 360 s. The harness stopped its own process. Both partitions verified independently, with 41 and 24 combinations and native execution times of 218.4 and 43.3 s. |

The reduced tee retains every assigned demand but omits unused combinations. The smaller [size-1 tee](bridge-tee.json) uses six assignments and 24 combinations. Its uninterrupted design completed in 48.4 seconds.

## Reproduction on a licensed desktop

1. Build the regression executable in Release. Use the disposable `--batch-box csibridge`, `--batch-tee csibridge` or `--batch-precast csibridge` fixture. Retain the source inventory and analysis sidecars.
2. Use `--bridge-reference <job-id> 900` for the original full box or tee. For full precast use `--bridge-reference <precast-job-id> 360`. For the reduced tee use `--small-reference <tee-job-id> 4 false`. This removes unused combinations on a scratch copy, reanalyzes it and runs an uninterrupted reference with a 360-second deadline.
3. The runner launches the installed CSiBridge executable with `design.bdb /B P /C` on a fresh copy of the saved input. Record the PID, exit code, elapsed time, before and after file hashes and request statuses. Retain the reference folder printed by the runner. A successful process exit alone does not establish a valid output.
4. For incomplete runs use `--unverified-reference <reference-folder> <output.json>` to preserve the scope and duration without claiming a numerical comparison. Inspect solver messages and the native application before retrying. Share model files with a vendor only after obtaining authorization.

All these cases remain unverified. Batch completion cannot substitute for an uninterrupted reference.
