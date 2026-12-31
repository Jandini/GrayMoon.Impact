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

## Ultimate goal: continuously maintained differential recording (accepted direction)

Full recording is bootstrap/recovery, not a normal development operation.
The ultimate workflow is one incremental operation: select affected tests,
execute them with recording enabled, reconcile their actual results, and
synchronize the compact dependency index. Do not run the same selected tests
a second time solely to record dependencies. This is a target architecture,
not a claim that the current POC supports differential recording.

### Command contract

- `gm-impact index`: create a complete validated baseline or explicitly rebuild
  an incompatible/unrecoverable index.
- `gm-impact analyze --indexed`: read-only selection and explanation.
- `gm-impact run --indexed`: select, build/weave private output, execute the
  selected tests once, reconcile evidence, and incrementally publish the index.
  The normal long-term indexed run should maintain its own evidence.
- `gm-impact status`: expose generation, checkout/configuration identity,
  evidence freshness, unresolved changes and last update outcome.
- An explicit sync/recovery command can be considered later; a separate
  developer or agent sync step must not be required for the normal workflow.

### Phase 1 — synchronous, transactional run

1. Capture the input snapshot (HEAD, relevant tracked/untracked working-tree
   changes, build inputs and configuration) and the current index generation.
2. Derive the affected method set, including required fixture and shared
   dependency scopes, new/changed test definitions and conservative fallbacks.
   Build the necessary projects and weave private output only.
3. Execute the selected tests once with recording enabled. Reconcile actual
   execution, theory rows, group evidence, resource observations and outcomes.
4. For successfully reconciled passing methods, replace their old evidence
   with the new complete evidence; preserve evidence for untouched methods.
   Remove obsolete dependencies only where the replacement evidence is
   complete. Handle additions, removals, renamed methods and dictionary ID
   remapping explicitly. Shared group evidence must not be truncated by a
   partial run; preserve or conservatively widen groups until their relevant
   consumers have been revalidated.
5. Verify the input snapshot and generation again before publication. Publish
   via validated atomic replacement and a per-index writer lease/generation
   compare-and-swap. Never overwrite a newer generation or mark a different
   working tree as tested. Detect changes during build/execution/publication;
   retain the prior valid index, report stale/pending evidence and retry or
   widen on the next run.
6. Return from `run` only after this synchronous publication completes or
   its failure has been explicitly reported. Test pass/fail and index update
   success/failure are separate outcomes; do not claim a synchronized index
   when publication failed. Failed, skipped, canceled or incomplete evidence
   must not silently advance the validated baseline or remove known edges.

An index generation must describe the inputs actually observed, including
uncommitted edits, rather than merely the latest Git commit. Maintain
per-test evidence provenance or an equivalent conservative dirty-set model:
advancing the comparison cursor must not erase outstanding invalidations for
untested methods. On commit, branch switch, rebase or concurrent edits,
reconcile identity and freshness rather than assuming HEAD equality is enough.
If the previous generation cannot be compared safely, fall back to a wider
run or explicit rebuild.

### Compact update model

Maintain efficient file-to-test lookup and a reverse test-to-dependency
lookup (including shared scope membership), reusing compact integer
dictionaries and postings. Stable identities must survive dictionary
compaction; IDs are generation-local unless a stable-ID scheme is chosen.
Prefer a small batched delta or in-memory reverse lookup plus validated
snapshot replacement over an always-running database or daemon. Measure
before committing to an on-disk reverse index, journal, or incremental
segment compaction. Preserve the existing small-memory and AOT objectives.

### Phase 2 — optional background publication

Only introduce asynchronous publication if profiling shows that the
post-test reconciliation/index update materially delays the agent.
The agent may continue editing after a successful test result while a
background publisher processes immutable, captured evidence for the exact
tested snapshot. Background processing must never read mutable source/build
outputs to infer what was tested, publish stale evidence over newer evidence,
or imply that in-flight edits passed. Serialize writers, use durable
pending-generation metadata and atomic conditional publication, and recover
safely after process interruption. A later `run` must reconcile or
conservatively account for pending updates. A daemon is not a prerequisite;
the synchronous design remains the default until concurrency correctness
and a real latency benefit are demonstrated.

### Acceptance criteria

- Initial full recording followed by multiple small source and JavaScript
  edits without routine full re-recording.
- Actual filtered execution, dependency additions and removals, new tests,
  deleted tests, changed fixtures and DI changes covered by regression tests.
- Untouched evidence retained; no duplicate test execution for synchronization.
- Race tests for edits during recording/publication, parallel runs, interrupted
  writes, branch switches and uncommitted-to-committed transitions.
- Compare incremental generations and selection against fresh full recordings
  and shadow executions; measure missed failing tests, selected methods and
  rows, build/weave time, recording overhead, publication latency, file size
  and peak memory on GrayMoon.
- Preserve conservative fallbacks and full-suite merge validation. Runtime
  history is evidence, not proof of independence after arbitrary edits.

Implementation order: finish the current precision and real execution
benchmark, then implement synchronous differential recording and publication,
then assess whether background publication is worth its added complexity.

## Precision investigation and v6

GrayMoon v5 indexed 8,090 methods in 243 KiB, but all 6,117 App methods
were managed-uncertain. The workspace query class benchmark ran the entire
App project (12,063 passing rows). Source inspection confirms that pure
Branch Activity Jint scripts load JavaScript directly and should normally
be independent of the query service. Do not assume they are excluded merely
because the project-level run passes.

V6 adds a distinct call-site ID to each uncertain operation, preserving the
calling method, target operation and source mapping. Optional diagnostics
report each reason's scope and distinct consuming-method count, with samples,
and identify module-wide/unmapped source fallbacks and identity uncertainty.
The compact index does not contain these verbose diagnostics. Selection
reports distinguish observed consumers, uncertainty-only additions, the union,
and command-line filter overflow. The real benchmark reports actual Branch
Activity/script rows.

Exact path observations (including Directory.Exists) no longer match every
descendant; enumerations retain conservative directory-prefix dependencies,
encoded with a trailing slash. Supported read/scan overloads preserve their
arguments through the inserted probe. Pure directory path queries, IL opcode
metadata, platform detection and CollectionsMarshal.AsSpan are not opaque
execution. Actual process launch, dynamic code generation and other native
interop remain conservative. These changes address confirmed false-positive
mechanisms; the precise cause of project-wide App uncertainty must be
established from the next real recording's provenance. V5 requires reindexing.

## V7 precision and elapsed-time benchmark

V6 diagnostics established that source-less Roslyn inline-array and collection
expression infrastructure was incorrectly mapped to all assembly source files,
and that MemoryMarshal.CreateReadOnlySpan introduced project-wide uncertainty.
V7 does not assign independent source dependencies to the recognized
CompilerGenerated infrastructure types/methods when they lack source ownership;
the originating user code is recorded normally, and opaque operations in
those helpers remain instrumented. Unknown generated types retain conservative
fallback. MemoryMarshal.CreateSpan/CreateReadOnlySpan and CollectionsMarshal.SetCount
are memory/list operations, not dynamic execution. Managed uncertainty is widened
only inside recorded compilation ownership, not for projects merely reading a
C# file as text. Explicit observed resource consumers are still selected.
V7 requires rebuilding an older index. Historical evidence remains experimental.

Indexed method filters no longer silently fall back to the whole project at
15,000 characters. The runner uses a generated VSTest RunConfiguration/TestCaseFilter
settings file for larger expressions, keeping the original project build and
one test invocation. Projects with preconfigured runsettings are explicitly
rejected for this transport until preserving their existing settings is supported;
the small-filter path is unchanged. Integration coverage exercises >15,000-character
filters with an excluded failing test, and real compiler-generated inline arrays
and collection expressions. The VSTest settings transport follows
https://learn.microsoft.com/en-us/visualstudio/test/configure-unit-tests-by-using-a-dot-runsettings-file.

The GrayMoon benchmark records per-project build, preparation/weave, test and
reconciliation durations; it executes the actual workspace query change first
with indexed selection, then with the full suite on the same runner and same
modified checkout. The full-suite control has warm build outputs, favoring the
control rather than exaggerating Impact's savings. Wall time is measured by
/usr/bin/time, not inferred from the fraction of selected tests. The comparison
records actual test rows, Branch Activity/script rows, wall-clock reduction and
speedup, project durations, and both exit codes. Full recording cost is tracked
separately from each edit/run; differential recording is not yet implemented.

## V8 observed-dependency refinement

The successful v7 real benchmark (GrayMoon baseline
1df4e7040607a3b549c897ffc1d4762d111c7ce5) reduced workspace-query execution
from 527.70 s to 133.86 s (74.63% reduction; 3.942x), with 4,475 of 15,610
test rows and zero Branch Activity ScriptTests rows. All selected tests
passed; the full warm control passed with 52 skips. The initial recording
was about 16m46s and is separate from iterative execution. Incremental
recording is still not implemented.

The dominant remaining issue is the observed 2,802 App methods for the query
class, versus only 30 uncertainty-only additions. V7 provenance shows
113,690 module-fallback entries in App. V8 recognizes sealed CompilerGenerated
Roslyn anonymous containers without independent source ownership. The
originating user code and actual user callbacks remain instrumented; unknown
helpers remain conservative. Managed span reinterpretation (MemoryMarshal
AsBytes/Cast) is not opaque execution.

Optional GRAYMOON_IMPACT_TRACE_PATH, together with the existing diagnostics
directory, writes dependency.tsv: per-target direct/type/module probe causes,
exact file reads and directory-prefix observations, distinct consumer
counts, shared/local scope and sample test. Counts overlap; the summary
counts distinct methods. This is diagnostics-only, not a larger index.
The benchmark traces the actual workspace query source and repeats the
same-run indexed/full timing comparison. The next priority depends on
those measurements, not on arbitrary test exclusions. V8 requires rebuilding
older recordings.

## V9 source ownership for state machines

V8's completed benchmark selected 1,349 methods and executed 2,268 of
15,684 test rows, all passing, with no Branch Activity script rows.
Wall time was 120.44 s versus 632.86 s for the full warm control (80.97%
saved; 5.255x). App managed uncertainty was 17 of 6,289 methods and
module-fallback provenance had fallen to 6,406 entries. The new evidence
showed residual module-wide attribution from async kickoff methods whose
PDB sequence points were emitted on nested MoveNext bodies, including
VersionConsumerReader.LoadAsync (286 consumers). These counts overlap.

V9 uses explicit AsyncStateMachineAttribute, IteratorStateMachineAttribute
and AsyncIteratorStateMachineAttribute metadata to associate a kickoff
method with the documents of its generated state machine, using only
types in the same module. If no precise state machine mapping is available,
the source document set of nested methods is propagated to their enclosing
type before the existing type/module fallback. Unknown code retains
conservative fallback; user code and continuations are still instrumented.
Only the known source-less compiler-generated ComputeStringHash helper
is added to the infrastructure exclusion. Existing compilation-closure
checks and uncertainty policy are unchanged. V9 requires a fresh index.

Tests cover async-only types, synchronous and asynchronous iterators,
partial classes with separate async/sync source files, and an actual
selective run after an async-only source modification. Provenance now
reports distinct consumers per mapping category and module-only consumers.
The real GrayMoon benchmark reports actual same-run full/selected Branch
Activity rows, enforces zero script rows for the workspace edit, and
profiles the slowest selected classes using summed TRX test durations
(not elapsed wall clock). The complete suite and indexed run continue to
use the same fresh GrayMoon main checkout; comparisons to older runs
may involve different GrayMoon revisions and runner performance.


## V10 implementation

The synchronous differential generation, scope-preserving merge, structural guards and local sibling-worktree reuse are implemented as described in [Differential indexing](differential-indexing.md). V9 requires a one-time compatible bootstrap. The earlier target architecture and historical measurements above are retained as design history; V10 validation is a separate gate.
