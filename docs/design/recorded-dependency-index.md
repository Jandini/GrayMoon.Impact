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

Local index storage is user-specific (binary .gmi in v4), not a committed repository artifact.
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

## Compact index v4

The .gmi format replaces the repeated-name JSON v3 index. It is a read-mostly,
versioned binary snapshot, not a general-purpose database.

- Global project and dependency-path dictionaries; sorted project-local method
  dictionaries and varint result counts. Names are stored once in the relevant
  dictionary and never embedded in dependency postings.
- Each posting is an immutable integer set. The encoder chooses the smallest
  payload among delta varints, gap/run-length pairs and dense bitmaps; empty and
  universal sets have no payload. Shared dependencies are represented by a
  universal set and never expanded into per-method name lists.
- Recording appends ascending IDs into adaptive builders, promoting sparse
  integer buffers into bitmaps before their payload exceeds a dense bitmap.
  Only one method's cases are visited at a time during inversion.
- Selection looks up the exact path and its ancestors in per-project hash
  dictionaries, unions postings and uncertainty into a bitset and resolves
  names only when constructing the bounded VSTest filter.
- The binary payload is streamed through Brotli, with a SHA-256 checksum and
  format magic. Decoding checks dictionary uniqueness, counts, posting bounds,
  truncation and a bounded allocation budget. A temporary snapshot must read
  successfully before atomic replacement; the previous JSON format requires
  reindexing. Status reports rejection reasons and compact file statistics.
- No added runtime packages, database engine, dynamic code generation or
  reflection-based serialization. The storage layer uses standard .NET APIs.
  Native AOT publishing of the entire tool remains separate validation work.

Regression coverage includes sparse, run, dense and universal sets, random
unions, malformed payloads, checksum corruption and a synthetic 12,000-method,
400-shared-file index. This is a storage regression, not a measured GrayMoon
benchmark.

Design rationale: https://www.elastic.co/blog/frame-of-reference-and-roaring-bitmaps
and https://clickhouse.com/blog/clickhouse-full-text-search-object-storage.

## Derived xUnit test attributes

The recording weaver walks attribute base types using Cecil metadata and caches
classification per attribute identity. Custom attributes derived from Fact or
Theory, including multiple inheritance levels and attributes in referenced
assemblies, receive the appropriate method-entry probe. Unresolved unrelated
attributes are not treated as tests; reconciliation still rejects any passing
case without entry evidence. Resolution never executes an attribute constructor.
The integration fixture exercises a derived Fact and a derived Theory through
recording, compact-index persistence, and filtered test execution.

The gated GrayMoon run also exports the compact snapshot, per-project index
statistics, status resource measurements and temporary JavaScript/Worker
selection reports when complete. Probe edits are restored in the runner clone;
no GrayMoon repository changes are pushed.

## Scoped evidence and v5

Static initialization, fixture methods and custom xUnit attribute constructors
enter lexical AsyncLocal groups. An outer IL finally restores the previous
scope on normal and exceptional exits. Groups retain transitive evidence and
are linked to cases by fixture declarations, type/method usage and static field
references. Unclaimed groups and observed overlapping contexts remain shared.
Unknown file-resource access is tracked separately from unresolved managed
execution. C# selection is scoped to recorded compilation ownership and
observed dependencies; non-C# changes retain conservative resource fallback.
This does not prove that an external process cannot read C# source as data or
that changed DI wiring cannot create a new execution path. Full-suite checks
remain necessary. Index v5 persists resource uncertainty and source ownership.

The real class benchmark changes the operand order in
WorkspaceRepositoryLinkListQueryService.GetPageAsync in a disposable GrayMoon
checkout. Impact executes its selected plan and preserves actual TRX rows and
the JSON report; the diff is restored. It does not push GrayMoon changes.
