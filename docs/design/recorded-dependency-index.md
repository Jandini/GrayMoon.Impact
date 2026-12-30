# Recorded dependency index — POC

Weaving is for index creation only. Normal analysis uses Git and a local reverse
file-to-test index; normal execution builds and runs original uninstrumented
assemblies. No consuming repository package or source edit is required.

## Implementation

- `gm-impact index`: clean checkout, inventory and build once per test project,
  private sibling output copy, portable PDB source mapping, Mono.Cecil IL
  method-entry probes, supported file/directory calls, serial VSTest in-process
  collector, exact method inventory and TRX counts, atomic local index.
- `gm-impact status`: baseline and recording completeness.
- `gm-impact analyze --indexed`, `gm-impact run --indexed`: Git diff against
  recorded commit, lookup and filter, ordinary build/test; explicit opt-in.
- `gm-impact run --indexed --shadow`: full suite with missed failing method
  reporting. Existing project and static experimental selection remain available.

## Limitations

This initial slice targets net10.0 xUnit/VSTest and unsigned portable-PDB
assemblies. It uses a managed recorder component and existing Cecil dependency;
a separately packaged managed weaver and verified Native AOT selector are not
yet delivered. Native AOT target instrumentation must happen before native
compilation and is not implemented. Shared xUnit fixtures are recorded conservatively at project scope;
parallel recording is disabled. Implicit methods without visible PDB sequence
points inherit the known source documents of their declaring/enclosing type,
with a module-wide source fallback for generated standalone helpers. Skipped
cases remain uncertain. Lifecycle evidence is checked against test
entry probes and TRX, but background work and shared static initialization can
still produce ambiguous dependencies. Resource access supports selected direct
one-string file/directory calls (including JavaScript read through .NET);
native IO, subprocesses, external libraries, indirect resource resolution and
JavaScript engine imports are not comprehensively traced. DI concrete method
execution is captured, not all registration/resolution relationships. Unmapped
probes and unsupported detected calls widen the recorded scope.

Historical evidence does not prove independence after an arbitrary edit. New
branches and changed DI wiring can introduce previously unobserved dependencies.
The indexed path is experimental, not a merge gate. Incremental recording,
structural invalidation, robust fixture/background scopes, exact theory case IDs,
per-project partial index use and performance measurement are follow-up work.

Local index storage is user-specific JSON, not a committed repository artifact.
No server or daemon is required. Index creation runs repository code, just like
a regular test run; use only trusted repositories.

## Test identity reconciliation (index v3)

The recorder scopes probes by VSTest case GUID and separately counts woven
method entries. TRX testId joins results to cases; a canonical method name
normalizes parameter suffixes, and the woven entry must corroborate the identity.
Deferred theory rows may share one lifecycle case. All rows of a theory are
selected together. Skipped rows remain uncertain; conflicting identities and
missing entry counts reject the recording. To preserve raw failure evidence,
set `GRAYMOON_IMPACT_DIAGNOSTICS` to an external directory before indexing.
This opt-in can retain local paths and test output. The POC CI job uploads
recording, TRX, probe map and error diagnostics for failed projects.

## Validation gate

Pushes run the full cross-platform Impact build, regression suite, installation
smoke tests, and packaging validation, without cloning GrayMoon. For a real
GrayMoon recording, manually dispatch the Build workflow on `poc` with
`record_graymoon: true`. The recording job depends on both the complete test
matrix and packaging for the same revision; a failing prerequisite prevents
the GrayMoon clone and recording.

An explicitly authorized push to `poc` with `[record-graymoon]` in the head
commit message can also request this gated run, for clients that cannot
manually dispatch workflows. Ordinary pushes remain validation-only.
