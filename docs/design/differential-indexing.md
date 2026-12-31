# Differential indexing — version 10

## Objective

Record the complete suite only for bootstrap, incompatible inputs and recovery.
For a normal indexed run, select, build and weave private outputs, execute each
selected project once, reconcile actual VSTest results, and synchronously commit
one dependency generation. No agent-managed synchronization or daemon.

## Command contract

- gm-impact index: explicit clean bootstrap/rebuild. Existing checkpoint and
  opt-in project concurrency remain available.
- gm-impact run --all --indexed: explicitly execute and record the full suite
  once, including a dirty checkout.
- gm-impact run --indexed: use the latest compatible local generation, or
  inherit a clean baseline from a sibling Git worktree at the exact commit.
  Without one, fall back to the ordinary selection and report how to bootstrap.
- gm-impact analyze --indexed and run --indexed --dry-run: read-only preview.
  Actual execution may widen a project after inspecting compiled metadata.
- gm-impact run --indexed --shadow: compare selection against an ordinary full
  execution without changing the index.
- gm-impact status: show anchor, tested HEAD, generation ID, pending input
  delta, skipped rows and index size.
- Ordinary commands without --indexed retain their prior behavior. Explicit
  --base is supported when its resolved commit equals the generation anchor
  and selects the cumulative changes plus dirty reversions. --head,
  --merge-base and explicit --solution retain ordinary project selection,
  without publication.

JSON reports preserve test outcomes and include stable diagnostics:
differential-index-synchronized, differential-index-current,
differential-index-pending. Passing tests do not imply that a failed evidence
transaction was published.

## Index identity and worktree reuse

The local file remains keyed by SHA-256 of absolute checkout path and
configuration. The clean reusable cache is keyed by Git common directory,
configuration, exact anchor commit and environment identity (SDK, installed
runtimes, recorder/tool binary hashes, OS and architectures). Cache contents
are checksummed and must be a complete clean generation. Re-root only to a
sibling checkout in the same Git common directory; never copy a dirty cursor
or update its parent. Adoption during a read-only preview does not write.
A successful local run materializes an independent generation. Each checkout
has its own writer lease; shared clean cache publication is atomic and
best-effort. V9 does not have scope ownership and input generations; a new
V10 baseline must be recorded once. Existing incompatible files are not
overwritten until successful publication.

This compatibility gate is not a hermetic build proof. Ignored inputs,
floating package restores, path-sensitive tests, external services,
user-specific configuration and environment variables may differ across
worktrees or between runs. Rebuild after relevant external changes. Only
trusted repositories are supported.

## Snapshot and transaction

The generation records an anchor commit, tested HEAD, and ordered path/kind/
content-and-mode hashes for every tracked or unignored input differing from
the anchor. The delta is the symmetric difference from the previously
recorded working tree, not simply git diff HEAD. A reverted dirty file remains
a new change. On commit of already-recorded dirty contents, advance the
anchor without executing tests again. On history changes compare against the
old anchor; if it cannot be resolved, fall back rather than assume equivalence.

The writer lease is held across planning, building, execution and publication
and is shared with full recording/checkpoint writers. Verify source fingerprints
and file snapshots around execution and immediately before atomic publication;
recheck the environment and the local generation. Publication is a checksummed
temporary file, read-back validation and atomic replacement. A file edit after
the last verification does not change the recorded snapshot; the next run sees
it as a pending delta. This does not lock the developer's editor.

All selected projects must pass and reconcile before any cursor advances.
A failed, canceled, timed-out, incomplete or unreconciled run retains the
previous generation. Previously passing rows that become skipped reject the
update; known skips retain their old evidence and uncertainty. New structural
test inventories require full recording. A complete passing project can replace
obsolete dependencies; partial runs only union evidence.

## Shared scopes and structural fallback

V10 persists lexical scope names, direct observed dependencies, uncertainty
and compact consumer postings. Merge old and new scopes by stable method
identity. Apply new group edges to the union of their old/new consumers.
A previously unknown partial scope widens to all project methods. Preserve
historical edges on partial runs, because the phase-2 experiment demonstrated
natural nondeterminism even between full recordings. Only a complete project
can remove obsolete observations. Full-project results with known skips retain
the matching old skipped-method evidence. ID remapping uses stable FQN names,
not numeric IDs from a different generation.

Structural changes (new/deleted files, unsupported inputs, changed test
definitions/linked inputs, project inventory) record the full current suite.
For modified C# with no observed consumers in an owning project, record that
project. For selected projects, hash original Cecil metadata, static initializer
bodies and methods containing recognized DI/activation/dynamic wiring calls.
If the signature changes or is unsupported, widen to full project **before**
starting tests. This is an additional guard, not a proof that all arbitrary
reflection, new dynamic execution paths, resources or custom DI behavior are
captured. Runtime selection remains experimental; use full-suite merge gates.

## Validation

Cross-platform fixtures exercise real builds and VSTest, newly observed links,
consecutive dirty edits, unchanged repeats, failure retaining identical index
bytes, commit transitions, dirty resource reversions, structural test inventory,
worktree adoption, and edit-before-execution rejection. Unit tests validate
scope union, unknown-scope widening, skipped rows and compact round trips.

The gated Windows/Ubuntu real benchmark pins the historical public GrayMoon
commit and SDK 10.0.401. It bootstraps once, creates a sibling worktree, adopts
the index without tests, makes a behavior-preserving leaf edit, executes a
second JavaScript edit without discarding the first, and commits already-tested
contents locally. It preserves TRX, reports and actual elapsed times. It checks
that the original worktree generation stays unchanged. No GrayMoon changes
are pushed and no package is published.

Do not claim safe exact-equivalent differential selection until wider mutation,
shared-fixture, branch/rebase, structural and interrupted-write shadow tests
have passed. Do not add intra-project concurrency or background publication
until those correctness gates are satisfied. Full-suite execution remains the
merge safety net. The original investigation's 12.45x partial/full elapsed
ratio is evidence of potential, not a validated V10 speedup.


## V11 structural guard refinement

The first real Ubuntu V10 run recorded all 8,266 methods in 12m 11.9s and
inherited the clean baseline in 8.2s without running tests. Its first leaf
edit passed 15,077 rows (52 skipped) and synchronized, but both selected
projects widened because the combined structure signature changed or was
unavailable. The exact triggering members were not present in the V10 logs.
GitVersion.MsBuild produces build-context-dependent version strings and is
one plausible source; the pinned build-only comparison must establish this.

V11 separates only straight-line, unique own-string-field assignments in
static constructors from their strict opcode/field/metadata signature. It
still stores the full value hash and whether the type has external IL
references within the prepared closure. Changed values select historical
lexical scope consumers plus managed uncertainty; missing ownership for a
referenced initializer, changed reference status, new initializer inventory,
metadata differences or behavioral initializer changes still force the full
project. The method filter is widened before test execution, not afterward.
No type names or GitVersion-specific exceptions are hardcoded. The prior
heuristic's limitations for reflection and unobserved external inputs remain.

The independent build-only gate compares parent clean, sibling clean and
sibling leaf-edited assemblies on both operating systems. It reports exact
changed metadata/member keys and observation errors, and blocks expensive
recording if the revised strict signature cannot be compared. Synthetic
Cecil regression cases cover literal values, consumers, uncertain tests,
missing ownership, structural/behavioral fallback and codec roundtrip.
V10 evidence requires a one-time V11 bootstrap due to the extra value hashes.
No performance improvement is claimed until real differential execution passes.


## V12 worktree-relative structural metadata

The V11 build-only gate demonstrated exactly 345 App and 370 Worker strict
member differences when compiling identical commits in different worktrees,
on both Windows and Linux. The same leaf edit within a single worktree
produced zero differences; no literal initializer changes were observed.
342 of the App differences and all 370 Worker differences involved Roslyn
file-local identities (generated regex/binder types and file-local classes).
The remaining App differences involve source-path literals and a state-machine
type referring to file-local metadata. GitVersion was not the observed cause.

V12 canonicalizes only the path-derived 64-hex component of Roslyn's
file-local symbolic identities, retains file stem/type suffix, and refuses
ambiguous canonical type identities. Scope identities use the same canonical
form; a collision can conservatively merge scope observations but cannot
authorize partial selection. Full generated method bodies are included in the
strict fingerprint, not skipped. The normalization covers symbolic member
references, type shape and compiler state-machine type attributes. It does
not alter IL string values that happen to resemble type names, or arbitrary
custom attribute data. Exact existing repository source document paths in IL
are compared relative to the checkout, for caller-file-path relocation.
This is subject to the existing worktree path-equivalence assumption: tests
that semantically depend on the absolute checkout name or external inputs
require independent validation. No actual target assembly behavior is changed.

Synthetic regression tests check equivalent relocated fingerprints, changed
generated bodies, different file stems, collision rejection, and exact
source document path normalization. The existing four build-only gates must
pass before the real differential benchmarks execute. V11 indexes require
a compatible V12 bootstrap because fingerprint and scope identities change.


## V13 resource-aware recording and console presentation

V12 passed the full differential workflow on Windows and Ubuntu. The pinned
JavaScript leaf selected 2,814 methods on Windows and 2,816 on Ubuntu,
including 1,418/1,419 Worker methods. Most of the over-selection is historical
resource and managed uncertainty rather than an observed script read.

V13 captures explicit paths for supported File reads, writes, deletes, copies,
moves, replacement, metadata and path-based stream constructors. Both source
and destination operands are recorded for copies/moves, including replacement
backup paths. Directory mutations record directory roots; temporary paths
outside the repository no longer contribute a blanket uncertainty marker for
these supported operations. FileStream and StreamReader instance calls inspect
only exact framework types, retain uncertainty for handle-only filenames,
subclasses and opaque streams, and preserve original operands/opcodes.

Simple *.extension file searches record a compact directory/suffix posting.
Lookup conservatively ignores recursion and suffix case. Other local patterns
retain broad directory evidence; patterns with path components retain unknown
resource evidence. Directory-name enumeration alone cannot observe an existing
file's content edit; it retains exact directory observations. Additions,
deletions and renames still trigger structural fallback. No JavaScript-specific
or project-specific rule is introduced. External processes, native operations,
unsupported handles and arbitrary dynamic inputs remain conservative. The
existing limitations regarding external/symlinked resources still apply.

V13 uses a new compact-index version and requires a fresh compatible baseline.
Regression cases exercise actual StreamReader/FileStream reads, scratch
filesystem operations, copy operands, a C#-only scan, suffix lookup and a
JavaScript mutation which must fail exactly its three consumers without
advancing the generation. Real benchmark diagnostics preserve uncertainty and
resource provenance, compare selected methods against V12 and reject a
non-improvement. Speedups are not established until the benchmark completes.

Interactive index/run output uses a Spectre Live display with one session
timer, a project completion bar, stable project rows, actual collector counts
and per-project durations. It clears the live view on exit, prints one final
index summary (or the normal run report), retains important diagnostics,
and never invents total test counts or ETA. Noninteractive index output and
JSON contracts remain unchanged.
