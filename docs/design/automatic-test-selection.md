# Automatic individual test selection — single-repository POC

Date: 2026-12-29. Status: design for implementation, not implemented or benchmarked. Target: GrayMoon.Impact `poc`. Owner's requested outcome: run only relevant tests on a local development machine, without reorganizing or annotating the repository under test.

## 1. Decision and scope

Retain the existing evaluated project graph, Git comparison, CLI, process supervision, VSTest execution and TRX verification. Add a second, automatic refinement stage inside affected test projects. The unit of selection is a discovered test method and its parameterized cases, not a test project or a manually defined feature. Class/project widening is an explicit safety outcome. No CodeGraph, mandatory Roslyn workspace, AI, test traits, naming conventions, test source modifications, GrayMoon-specific exclusions or runtime service. GrayMoon is a read-only benchmark consumer, not a dependency. All implementation changes belong in Impact.

This document supersedes the project-only/no replacement source index decision in docs/design/shared-dependency-engine.md for the standalone POC only. Preserve that document's independent future GrayMoon.Dependency boundary, correctness fixes, and full-CI policy. Multi-repository and package propagation remain separate work. Do not create or change any other repository. Native AOT is an objective to measure, not a requirement that blocks a working framework-dependent tool (see ADR 0003).

Current baseline (Impact poc f81b412d235aa77524713dbf221fca1099a49780): ProjectSelector selects whole projects, TestPlan contains no method filters, TestRunner executes dotnet test without a filter, ShadowComparison compares project membership only. The latest observed POC workflow succeeded; that is not evidence of individual selection. ProjectEvaluation.IsRestored still checks assets existence and test-package activation rather than full freshness. Finish restore and input-stability correctness before trusting narrowed execution.

## 2. User contract

From a normal repository worktree after installing the local development tool with dev/Install.ps1:

    gm-impact run
    gm-impact run --base HEAD~1
    gm-impact run --base origin/main
    gm-impact analyze
    gm-impact shadow --base HEAD~1
    gm-impact run --all

These examples use existing command vocabulary; preserve actual comparison semantics and document them explicitly. Default local comparison is current working tree/index (including untracked relevant sources) against HEAD; an explicit base covers the intended base-to-current changes, with committed-only versus dirty-tree behavior clearly reported. Add an explicit committed-only comparison option if needed; never silently change the meaning of --base. A merge base is explicit where appropriate. Handle adds, deletes, renames, staged/unstaged differences and untracked resources. No checkout/reset in the user's worktree. First invocation may require a baseline build or whole-project verification. Subsequent runs automatically reuse valid local evidence. No mandatory setup command or mandatory full-suite recording for ordinary statically traceable code.

analyze remains non-mutating with respect to checkout and does not restore/build; if fresh artifacts are absent, show provisional project selection with the missing prerequisite. run may restore/build and write only ordinary build outputs and Impact-owned cache. A dry run must distinguish provisional versus executable filters. --all bypasses refinement. shadow executes the complete suite and compares every failed test against the hypothetical fine-grained plan. Propose a temporary --selection project|test switch for A/B measurement and emergency opt-out; default test after validation gates, project during development until gated. This is not the old CodeGraph --level option. Do not silently enable experimental narrowing before verification.

## 3. Reuse evaluation

| Candidate | Inspected evidence | Decision |
|---|---|---|
| [TestTrace](https://github.com/matt-storey/testtrace/tree/a85bf64f7ba05226f9d0e07137c9b57c514b8592) | MIT license; Mono.Cecil 0.11.6; AssemblyScanner, MethodHasher, CallGraph, framework detectors, graph caching, filter emitter and design notes. Uses before/after IL manifests, polymorphism and fixtures. Documents a reflection blind spot and optional manual always-run patterns. | Primary candidate: adapt audited portions in-process with attribution, not a subprocess or wholesale fork. Strengthen assembly identity, path and uncertainty semantics. |
| [dotnet-tia](https://github.com/SebHenn/dotnet-tia/tree/45144ef92347075cfabdcbd436396bf31f3c2e5d) | MIT per README; Roslyn semantic graph, reflection widening, runner filter handling, replay and shadow. | Reuse design patterns and benchmark strategy. Do not load full Roslyn workspace in the normal path. Audit exact license/code before copying. |
| [TestDetta](https://github.com/selcukgural/TestDetta/tree/d2603bf8636d87801297b31b19c98ff79a666b47) | Apache-2.0 per README; recorded per-class coverage, syntax changes, fallback. | Reference optional runtime evidence and coverage recording design. Do not depend on naming heuristics or make instrumentation compulsory. Audit license/NOTICE before reuse. |

TestTrace reports small warm analysis times on its own fixtures, not on GrayMoon. It deduplicates some artifacts by simple name and resolves project output by convention; neither is sufficient for Impact's identity and build provenance requirements. Its documented reflection limitation must not become an undetected skip. No manual always-run list is an acceptance dependency. Preserve license and copyright notices for copied material, pin source revisions and document any local modifications and dependency license obligations. Compare Mono.Cecil with System.Reflection.Metadata in a small measured spike; prefer the former initially if the audited implementation saves time and meets footprint/correctness requirements. Do not implement two scanners. Verify package size, memory, cold start and trimming/AOT before making publication claims.

## 4. Architecture and processing

```mermaid
flowchart TD
  G[Git comparison and evaluated project graph] --> P[Existing project-level plan]
  P --> B[Verified baseline and current build artifacts]
  B --> M[IL and metadata diff plus source and resource changes]
  M --> R[Reverse dependency closure: old and new graphs]
  R --> U[Uncertainty and dynamic dependency widening]
  U --> D[Adapter discovery and exact test identity mapping]
  D --> E[Per-project and target-framework execution plan]
  E --> V[VSTest execution and TRX reconciliation]
  V --> O[Report, timings, evidence and local cache]
```

Suggested internal layout (one Core library, no new product/repository):
- Selection/FineGrained: orchestration, changed symbols, graph traversal, reason chains, uncertainty policies.
- Artifacts: evaluated output resolution, baseline/current build provenance and fingerprinting.
- Metadata: assembly scan, stable identities, IL normalization, graph construction and source/PDB mapping.
- Resources: static file-access/dataflow facts and optional runtime observations.
- Running: discovery, filter encoding, bounded invocation batches and result reconciliation.
- Existing Core.Tests and Cli.Tests: fixture builds, adversarial graph tests, end-to-end adapter tests, report compatibility.

Do not introduce abstractions without a second use or concrete test seam. Use existing IProcessGate, cancellation, bounded output and error conventions. Keep Git/project ownership responsible for coarse scope; the new engine owns only intra-project refinement.

### 4.1 Artifact provenance and baseline

Resolve TargetPath, configuration, TFM, RID, generated sources and actual reference/output closure through evaluated build information, not bin-folder guesses. Scan only the affected closure, including all relevant test assembly copies and local dependencies; validate same identity and bytes before deduplicating. Key assembly by build scope, project identity, full assembly identity and target; do not conflate duplicate simple names. Hash external assemblies and behavioral resources even if not scanned deeply. If copies differ or dependencies cannot resolve, widen the dependent scope.

Cache baseline manifest keyed by exact comparison commit/tree, SDK/MSBuild, configuration, TFM/RID, architecture and build inputs; use a separate isolated checkout/worktree for an absent committed baseline (never move the user's HEAD). Build with equivalent settings and prove all inputs are available, including submodules, imports, packages and generated inputs. Respect normal user-authorized restore/build boundaries. No automatic execution of unrelated repositories. When baseline cannot be built safely, run coarse plan and report why; optionally prime valid cache on a later unchanged build. Do not label dirty outputs as HEAD. Current artifacts must be built from current source; do not use timestamps alone. Revalidate before execution and after evidence collection. If files mutate, retry within a bounded limit or fail explicitly. Do not run stale binaries or claim success. Restore must establish freshness rather than just assets existence.

### 4.2 Changed nodes and reverse graph

Compare normalized IL and metadata across baseline/current, using PDB documents and Git hunks for traceability and conservative coverage of unmapped changes. Use stable full signatures (assembly scope, declaring type, generic arity, parameter and return types, modifiers), not metadata tokens or simple method name/parameter count. Normalize operand identities, branch targets and exception regions; account for generated async/iterator state machines and lambdas/closures. Hash semantic metadata including constants, attributes, fields, initializers, interfaces/base types, method signatures and layout. Inlined constants, changed overload resolution, source generators and changed package closure need old/new build evidence and widening if not resolved. Do not assume identical IL means inert if resources, build inputs or metadata changed.

Graph edges represent callers to callees, type/field reads and writes, constructors, static initialization, property/event accessors, delegates, virtual/interface dispatch (all possible implementations), generic instantiation, async/generated code, inheritance, fixture setup/teardown and discovery lifecycle. Include test helpers and dependencies reached through them. Traverse reverse closure from changed nodes across both old and new edges: removals and changed dispatch may exist only in the baseline. Account for added tests and changed test methods, fixtures, theory providers and test assembly configuration. Missing nodes, unresolved metadata, malformed PDB or unsupported semantics are uncertainty, not proof of irrelevance. Use file-level/type-level expansion where method mapping is ambiguous. Deduplicate graph nodes and use cycle-safe iterative traversal.

### 4.3 Non-IL resources and dynamic behavior

Generic resource nodes represent repository paths, embedded resource identities, build content and bounded directory/glob dependencies, not feature names. Extract constant and finite-set paths from IL string operations, Path.Combine, common file/directory APIs, resource loading, and interprocedural helpers; include all possible files when a helper uses a finite loop. Track shared path roots only when justified by dataflow; do not match basename or a coincidental string as proof. Track additions/removals for directory enumeration and negative existence checks. Link resource reads to caller methods and reverse test closure. Treat Razor/static web assets, JavaScript, CSS, JSON, fixtures, source-reading convention tests and external processes as behavioral inputs. JS import/script loading can add dependencies; do not need to implement a full JS call graph in the POC. Conservative file-level dependency is acceptable. Unknown computed paths or directory enumeration widen to all tests that may reach that reader, or the whole affected project if that set is not bounded.

Concrete GrayMoon evidence: main 42c9364fe22d8a0fc551ea4039622cbbde859d32, src/GrayMoon.App.Tests/BranchActivity/ActivityScripts.cs constructs paths with ConventionSource.AppDirectory, wwwroot/js/activity and a finite set model/layout/scene, reads each file via File.ReadAllText, then executes it in Jint. ActivityLayoutScriptTests invokes that helper. Therefore an activity-layout.js change must reach every test using a helper that can load it, not just tests named Layout. A C# repository service change need not select those tests if independence is established. Other script harnesses and source convention readers require the same generic analysis, not an ActivityScripts hard-coded adapter. Source-reading tests can observe otherwise IL-neutral edits.

Reflection, DI containers, assembly scanning, serialization, delegates, dynamic invocation, native code and external process behavior are not fully statically knowable. Model supported framework contracts (e.g. DI registration and constructor activation) only where resolution is evidence-backed. Unknown reflective targets may reach arbitrary changed types even if no direct call edge exists. Connect bounded possible targets or mark the invoking test/fixture/assembly as uncertainty and include it on potentially relevant changes. If reachability/side effects are unknown at the project boundary, widen all relevant tests. Never treat absence of a static edge as proof in an unresolved dynamic scope.

Optional runtime evidence phase: evaluate an isolated recorder patterned on TestDetta, capturing test-to-method and test-to-file/directory access with fixture attribution, async/background work and explicit collection completeness. Prefer proven instrumentation or coverage collectors, measure overhead, no source annotations, no permanent agent. Coverage proves observed dependency, not absence of future dependency; union it with conservative static evidence, invalidate on test/helper/resource/runtime changes and keep unresolved dynamic tests widened. Do not require a coverage run on every edit. Runtime recording is a candidate if static-only precision on GrayMoon is inadequate, not a guarantee of perfect selection. For unsupported platform/instrumentation, retain explicit safe fallback.

### 4.4 Test discovery and filtering

Use the existing VSTest adapter's discovered identities as execution truth (prototype discovery via supported Test Platform API or a lightweight discovery logger; do not rely on localized console text alone). Detect test methods from metadata for graph roots, then reconcile with adapter discovery including inherited tests, xUnit facts/theories, overloaded methods, custom attributes, dynamic data, shared fixtures and assembly lifecycle. Cache discovery only for exact test artifact, adapter/runner version, config and discovery-affecting inputs. Preserve current VSTest-only policy; MTP must fail explicitly if no supported execution route exists. Prioritize GrayMoon's actual xUnit adapter, add NUnit/MSTest only after end-to-end coverage; unsupported discovered identities run whole project, never silently omit.

Produce an execution plan per project/TFM with mode All, Filtered, None or Blocked, intended stable test identities, discovery completeness, filters/batches and reason chains. Execute ordinary tests using dotnet test and exact FullyQualifiedName predicates where adapter semantics support them. For theories select all cases belonging to the method, using only an adapter-verified expression; if exact identity cannot be represented safely, widen to class/project. Escape filter grammar and MSBuild forwarding separately, pass arguments through existing process APIs (no shell concatenation). Prefer verified prebuilt test invocation with --no-build/--no-restore after explicit successful restore/build; consider VSTest-native runsettings for long filters only after cross-platform adapter tests. Bound filter length, process argument length and batch count; avoid splitting shared lifecycle groups or changing isolation semantics. If safe filtering/batching is impossible or selected execution would cost more than the whole project, run the whole project with reason.

Reconcile TRX with expected discovered identities and TFM-specific result files, handling theory rows, skips and runtime enumeration. A missing expected test, mismatched or duplicate result, zero tests on a nonempty plan, aborted run or runner errors must not be passed. Unexpected tests are reported as over-selection; investigate filter behavior and avoid attaching incorrect evidence. On unsupported filter semantics, use an explicit whole-project retry only if safe, retain failed/partial evidence and never mask actual test failures. No affected tests is distinct from blocked or uncertain analysis. Ensure full-suite mode and existing exit codes remain compatible.

### 4.5 Cache and report

Store only local Impact-owned versioned data under a worktree-isolated cache root (determine Git exclude integration without committing modifications to target repo). Content-addressed manifests, per-assembly graph segments, discovery and optional observations; bounded size, atomic temp-and-rename writes, lock coordination, schema/engine versions and deterministic ordering. Key by comparison and complete input provenance. Corrupt/missing/stale entries are cache misses; no stale narrowing. No daemon, Node, database server, network telemetry or shared global workspace state. Avoid loading all third-party methods if external assembly hashes are unchanged; cap CPU parallelism and memory. Measure cache benefit against build cost.

Human output: changed files/symbols, selected/discovered counts per project/TFM, widening reasons, separate restore/build/discovery/analysis/test timings, and reason chain from changed input to selected test. JSON: version the contract, expose comparison scope, artifact freshness, planned and actual selection granularity, exact test identities, omitted counts only when discovery complete, fallback reasons, evidence completeness, and outcomes. Do not claim guaranteed coverage. Shadow must compare failures at actual method/case identity, not merely project membership; unidentifiable failure is indeterminate, not included. Keep required full CI unchanged.

## 5. Example acceptance scenarios

These are target behaviors, not measured selections or hard-coded feature policies.

| Input change | Required behavior |
|---|---|
| One method in WorkspaceProjectRepository | Discover directly and transitively affected tests in App.Tests, including callers through services/interfaces/fixtures. Exclude unrelated Branch Activity, AI and MCP tests only when their independence is established; include dynamic/convention tests where evidence requires. |
| One MCP handler or AI provider | Select all actual dependents including cross-feature callers, and omit unrelated tests on evidence. |
| activity-layout.js | Include every possible reader/test via Jint helpers and other consumers; no IL change required. |
| Shared DI registration, model/contract, central package or build changes | Widen as necessary, including whole-project/full-suite. |
| Changed/removed method, test, linked file, resource, fixture or theory data | Use old/new evidence, discover additions, widen if ownership or dynamic identity unresolved. |
| No source changes or comment-only C# edit | No tests only if all behavior including source-reading conventions is proven unaffected; otherwise include relevant readers. |
| Missing baseline, stale artifacts, unsupported reflection, corrupt cache, invalid filter | Safe project/full selection or explicit blocked/failure; never silent exclusion. |

## 6. Implementation and evidence gates

1. Establish baseline: confirm current CI, complete restore freshness, verify execution/input stability and existing project-level fallback. Add regression fixtures for defects. Record actual tool version and current project-level behavior.
2. Spike audited TestTrace scanner/hash/graph integration on synthetic multi-project fixtures. Characterize overloads, identical type names in different assemblies, virtual/interface calls, generic types, delegates, async/lambdas, fixtures, constants, generated code, removed edges and missing assemblies. Preserve notices. Measure scan versus build cost before expanding.
3. Build versioned baseline/current artifact manifests and fine-grained planner in shadow-only mode. Add uncertainty policy and dynamic resource dependency facts. Test JavaScript through a generic finite-set file-read helper and directory/path construction, plus reflection/DI and convention readers.
4. Implement adapter discovery, exact per-target test filters and TRX reconciliation. End-to-end fixture with facts/theories, custom names, data providers, multiple TFMs, large filters and skipped tests. Verify planned and actual IDs across Windows/Linux/macOS; fail on omissions and invalid evidence. Extend CLI, JSON and ShadowComparison; no change to the local installer contract.
5. Validate against an unmodified GrayMoon checkout. Use isolated temporary worktrees for historical commits and controlled mutation tests; never push or commit changes to GrayMoon. Run both targeted and full commands against identical artifacts and settings. Include WorkspaceProjectRepository, MCP, AI, JavaScript, common infrastructure, linked files and convention tests. Record actual discovery count instead of assuming the prior conversation's ~14k count remains current. Include representative narrow and broad changes and at least 30 historical changes where available. For each selected scenario introduce a controlled behavior regression in an isolated copy and check every reproducible new failing test is selected; distinguish preexisting failures/flakes and rerun when necessary. Measure cold/warm elapsed time end-to-end, selected/actual test counts, test duration, peak memory, cache size, fallback rate and analysis overhead versus current project mode and full suite. No guessed savings.
6. Gate default enablement: zero reproducible missed failing tests in benchmark corpus, no unresolved omission in synthetic tests, no evidence falsely marked complete, meaningful end-to-end improvement for narrow workspace-repository edits, demonstrable safe exclusion of unrelated expensive scripts where justified, and no unreasonable overhead on broad changes (thresholds proposed after baseline measurement). Shadow cannot prove absence of future misses. If static widening eliminates savings, evaluate optional runtime recorder and re-run gates; if uncertainty still prevents safe selection, report limitation rather than shipping unsafe exclusions.
7. Review implementation, run cross-platform CI, install locally with dev/Install.ps1, document actual commands, fallback behavior and benchmark evidence. Keep required full CI/integration tests as release/merge gates. Commit only to Impact poc; no PR merge, package publication or other repo changes without explicit request. Subsequent multi-repo work consumes GrayMoon.Dependency via its project/package topology contract, not by moving test-specific IL/runner logic into that library.

## 7. Risks and non-goals

Complete automatic minimal test selection for arbitrary .NET programs is not generally achievable. Reflection, arbitrary file access, external systems and mutable shared state can force wider execution. The product promise is safe, explainable acceleration with explicit uncertainty, not perfect minimality or universal zero misses. Do not use manual feature exclusion as a workaround. No mandatory trait taxonomy, no dependency on GrayMoon app/DB, no global profiler service, no custom test framework, no production repository modifications. Runtime mapping, choice of scanner, precise filter discovery transport, cache layout and quantitative latency budget require implementation evidence. This document is design only; no source changes or benchmarks are claimed.

## 8. Source references

- [Impact POC source at reviewed revision](https://github.com/Jandini/GrayMoon.Impact/tree/f81b412d235aa77524713dbf221fca1099a49780), especially Core/Selection/ProjectSelector.cs, TestPlan.cs, Core/Running/TestRunner.cs, ShadowComparison.cs, Core/ImpactPipeline.cs and Core/Projects/ProjectEvaluation.cs (under src/GrayMoon.Impact.Core).
- [Successful POC workflow](https://github.com/Jandini/GrayMoon.Impact/actions/runs/52542211388); not fine-grained test evidence.
- [GrayMoon ActivityScripts source](https://github.com/Jandini/GrayMoon/blob/42c9364fe22d8a0fc551ea4039622cbbde859d32/src/GrayMoon.App.Tests/BranchActivity/ActivityScripts.cs) and [ActivityLayoutScriptTests](https://github.com/Jandini/GrayMoon/blob/42c9364fe22d8a0fc551ea4039622cbbde859d32/src/GrayMoon.App.Tests/BranchActivity/ActivityLayoutScriptTests.cs).
- [TestTrace design](https://github.com/matt-storey/testtrace/blob/a85bf64f7ba05226f9d0e07137c9b57c514b8592/docs/design.md), [license](https://github.com/matt-storey/testtrace/blob/a85bf64f7ba05226f9d0e07137c9b57c514b8592/LICENSE), AssemblyScanner and CallGraph sources at the same revision.
- dotnet-tia and TestDetta READMEs at the pinned revisions in section 3. Review implementation and license before reuse.
