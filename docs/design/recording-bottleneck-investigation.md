# Recording bottleneck investigation — phase 2

Scope: development-only experiments on the Impact poc branch, with a pinned
disposable public GrayMoon checkout at 93f7e9742928f914980b9dd9e30616a6b634f10f
and exact SDK 10.0.401. Do not publish packages or indexes. No production
recorder optimization is enabled.

## Why change direction?

Phase 1 (run 52855203895) established that the dominant elapsed time is not
probe collection. Raw mean baseline/candidate seconds:

| Workload | Native | Baseline | Duplicate cache | No-op |
| --- | ---: | ---: | ---: | ---: |
| Ubuntu App | 883.07 | 887.66 | 872.37 | 860.98 |
| Ubuntu Worker | 233.20 | 238.23 | 228.20 | 227.45 |
| Windows App | 1253.06 | 1243.79 | 1206.75 | 1190.37 |
| Windows Worker | 1405.18 | 1370.53 | 1357.64 | 1342.00 |

All within-workload TRX row identities and outcomes matched. Windows Worker
returned 2737 rows (2695 passed, 42 skipped), Ubuntu Worker 2716 rows
(2664 passed, 52 skipped). Do not treat these as identical cross-platform suites.
Exact dependency evidence differed even between baseline repetitions; none of
the candidate timings qualifies as a validated production speedup. App allocated
about 214 GB cumulatively per run, not peak resident memory.

## Independent investigation lanes

* Configuration: Debug/Release/Release/Debug on one runner; report actual
  build/weave and recording times, host metrics, row identity/outcome matching,
  full decoded postings and uncertainty differences. Separate configuration
  indexes are mandatory. Two paired runs screen for at least 10% reduction, not
  statistical proof or cross-configuration selection equivalence.
* Profile: separate diagnostic run; process-wide approximate managed allocation
  deltas between collector start/end events, class and method totals, TRX
  duration by class, Git Trace2 event traces and command/region counts and time.
  Trace2 internal durations can overlap and omit process startup outside Git;
  diagnostic overhead means these timings are not performance comparisons.
  On Windows Worker request memory-mode WPR GeneralProfile when available;
  report capture status. This bounded ETW window may overwrite earlier events.
  Preserve ETL for WPA CPU/process/file I/O analysis; do not imply that analysis
  has already happened. Allocation deltas include background allocations and
  are not stack traces. Investigate allocation stacks only for identified hot
  classes. See https://learn.microsoft.com/dotnet/api/system.gc.gettotalallocatedbytes
  and https://git-scm.com/docs/api-trace2.
* Shards: run serial reference, group actual TRX classes using xUnit collection
  metadata, preserve explicit collection and class fixture boundaries, defer
  collections marked DisableParallelization, use up to four separate serial
  recorders with private staged outputs and TEMP/TMP/TMPDIR. Balance by serial
  TRX duration. Refuse unsupported assembly collection factories or explicit
  disabled parallelism. Require identical complete row multiset and exact
  partition membership; merge decoded postings by method identity, compare all
  edges, flags and source inventory. Timed sharding includes staging, host
  execution and reconciliation. Compare with serial execution time (conservative
  denominator; preparation excluded). This is not proof of safe parallelism for
  arbitrary external resources, global user settings, or shared fixture state.
* Differential: on App only, record baseline; select observed consumers of the
  pinned WorkspaceRepositoryLinkListQueryService.cs leaf expression plus managed
  uncertainty using existing index semantics. Clone a second disposable local
  checkout, make and commit only the equivalent expression change locally.
  Record selected subset and full shadow run from the same changed build.
  Verify selected row multiset and full shadow row multiset, compare union of
  old+new evidence and replacement of selected evidence with full shadow.
  No persistent index mutation, no claim of mutation detection. Missing links
  are explicit failures of equivalence, including natural recording variance.
* GC: App only, Release with workstation/server/server/workstation GC; require
  measured actual GC mode, compare wall, CPU, allocation, memory, collection
  counts, row identity and semantic evidence. Do not change runtime defaults.

Each matrix job executes its own smoke fixture before the real workload.
The smoke checks actual result coverage. No benchmark can substitute an
expected count for observed TRX rows. All evidence stays in local artifacts.

## Local Windows follow-up

Repeat with the same SDK and workload on the ordinary NTFS system drive and a
trusted Windows Dev Drive, including temporary directories and NuGet cache.
Do not change Defender exclusions or disable protection. On an administrator
PowerShell session use New-MpPerformanceRecording and Get-MpPerformanceReport
to attribute scanning overhead. Use WPR/WPA to distinguish process creation,
file I/O, CPU and scheduler waits. Hosted runners cannot establish the user's
Dev Drive or Defender effect. Keep SSD, power policy, Git version, exact
workload and build configuration documented and comparable.

## Promotion criteria

Do not adopt duplicate-hit cache based on phase 1. Any production sharding or
differential design needs repeatable complete evidence and intentional
regression/mutation tests, failure/interruption/cleanup tests, dirty input and
generation checks, stale asynchronous attribution and shared-fixture analysis.
Compare baseline variance before claiming exact equivalence or relaxing a gate.
A positive observed timing without correctness validation is a hypothesis only.
