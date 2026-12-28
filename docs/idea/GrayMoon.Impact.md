# GrayMoon.Impact — Product idea, architecture and implementation mandate

**Status:** Proposed design and autonomous implementation specification  
**Product:** GrayMoon.Impact  
**Command:** gm-impact  
**Scope:** Standalone .NET test impact analysis and execution  
**Audience:** Developers, autonomous coding agents, maintainers and CI engineers

## 1. Engineering mandate

Act in three distinct roles:

| Role | Responsibility |
|---|---|
| Principal Software Architect | Architecture, technology selection, dependency boundaries, selection semantics, performance, extensibility and simplicity. |
| Senior .NET Engineer | Production-quality implementation, test-driven development, packaging, terminal experience and CI/CD. |
| Critical Engineering Reviewer | Find false-negative test selection, unsafe assumptions, incorrect Git semantics, race conditions, resource leaks, inefficient processes, misleading output and packaging defects. |

The GrayMoon.Impact repository is already checked out. Inspect the actual checkout, existing configuration, conventions and licence before implementation. Work autonomously, make evidence-based decisions, implement incrementally and validate the real integrations early. Do not stop at scaffolding or a design document. Deliver a working, tested and locally installable product. Do not publish externally or create releases without explicit authorization.

This document specifies intent and acceptance criteria, not verified implementation results. All upstream command syntax, compatibility claims, performance and supported platforms must be checked during implementation. If the intended CodeGraph implementation cannot provide dependable selection, retain a working conservative tool and report the limitation rather than inventing capabilities or building a replacement graph.

## 2. Product vision and motivation

AI-driven and test-driven development increase the number of regression tests. Those tests protect established behaviour and must be retained. Repeatedly executing the entire suite after every small change creates increasingly expensive feedback cycles, including GitHub Actions costs.

GrayMoon.Impact answers a narrow question: given a known Git comparison and a current repository checkout, which existing .NET tests could be affected and should run?

Use the tools already available:

1. Git determines what changed.
2. CodeGraph determines potentially affected code and test files using its existing index.
3. GrayMoon.Impact translates evidence into a conservative, executable test plan.
4. The installed .NET SDK and appropriate runner execute the tests.

The same core must work for human developers, AI agents, Git worktrees, GitHub-hosted runners and self-hosted runners. No GrayMoon Desktop, GrayMoon MCP, GrayMoon Engineering, AI inference or harness-specific dependency is required. GrayMoon.Engineering can recommend or orchestrate it independently later.

The value proposition is deterministic orchestration, safe fallbacks, fast feedback and consistent human/machine output. It is not test deletion, minimization, mutation testing, coverage collection, or another dependency graph.

### Non-goals

- No replacement for CodeGraph, additional persistent code index, database or custom graph engine.
- No production source or existing test modifications, added xUnit traits, naming conventions, generated test annotations or coverage instrumentation.
- No production compilation solely to analyze changes.
- No AI-based selection, MCP server, desktop UI, web UI, background service, telemetry, distributed executor, or heavyweight plugin/configuration infrastructure.
- No claim of equivalence to the entire regression suite; full-suite testing remains the final integration safeguard.
- No initial cross-repository impact analysis. The standalone repository is the unit of operation; future GrayMoon orchestration may supply downstream repository context without making the core depend on GrayMoon.

## 3. Product identity and technology decisions

| Property | Requirement |
|---|---|
| Repository / product | GrayMoon.Impact |
| Public NuGet tool package ID | GrayMoon.Impact |
| Executable | gm-impact |
| Target | .NET 10 LTS; modern C# |
| Distribution | Native AOT preferred; framework-dependent alternative if evidence warrants it |
| CLI parsing | System.CommandLine |
| Terminal rendering | Spectre.Console (not Spectre.Console.Cli) |
| Serialization | System.Text.Json source generation |
| Versioning | GitVersion, build-time only |
| Initial test support | xUnit |
| Dependencies | Existing Git, CodeGraph and .NET SDK executables |
| Platforms | Windows, Linux and macOS, subject to actual validation |
| Package versions | Central Package Management, pinned stable mutually compatible dependencies |
| Licence | Preserve repository licence; if absent, identify as a decision for maintainer, do not invent one |

Native AOT is a preference because a repeatedly invoked CLI benefits from startup latency, predictable deployment and low runtime overhead. It is not automatically smaller than a framework-dependent tool. Measure compressed package size, installed size, executable size, startup latency and peak memory, and make an evidence-based choice. AOT does not remove the need for the SDK, Git or CodeGraph when those capabilities are used.

Use nullable reference types, deterministic builds, analyzers, explicit dependency composition, cancellation tokens, robust asynchronous process handling, typed data models and source-generated serialization. Avoid reflection-based discovery, dynamic assembly loading, unnecessary hosting/DI frameworks and excessive architectural ceremony.

## 4. Architecture

Suggested layout; adapt to the actual repository and avoid fragmentation without benefit:

~~~text
GrayMoon.Impact/
├── .config/
│   └── dotnet-tools.json
├── .github/
│   └── workflows/
├── docs/
│   ├── idea/
│   ├── architecture.md
│   └── decisions/
├── src/
│   ├── GrayMoon.Impact.Cli/
│   │   ├── Commands/
│   │   ├── Options/
│   │   ├── Output/
│   │   │   ├── Rich/
│   │   │   ├── Plain/
│   │   │   └── Json/
│   │   └── Program.cs
│   ├── GrayMoon.Impact.Core/
│   │   ├── Abstractions/
│   │   ├── Analysis/
│   │   ├── Planning/
│   │   ├── Execution/
│   │   ├── Models/
│   │   └── Policies/
│   └── GrayMoon.Impact.Infrastructure/
│       ├── Git/
│       ├── CodeGraph/
│       ├── DotNet/
│       ├── Processes/
│       └── FileSystem/
├── tests/
│   ├── GrayMoon.Impact.UnitTests/
│   ├── GrayMoon.Impact.IntegrationTests/
│   └── Fixtures/
├── Directory.Build.props
├── Directory.Packages.props
├── GitVersion.yml
├── global.json
├── GrayMoon.Impact.slnx
└── README.md
~~~

Dependency direction: CLI -> Core and Infrastructure; Infrastructure -> Core contracts; Core -> no console or tool-specific presentation dependencies. Keep external JSON contracts within adapters and translate them into domain evidence. Do not introduce an interface for every class. Prefer test seams at external processes, time, filesystem and genuinely replaceable provider boundaries.

~~~mermaid
flowchart TD
    U[Developer / AI agent / CI] --> CLI[System.CommandLine]
    CLI --> O[Impact orchestration]
    O --> G[Git adapter]
    O --> C[CodeGraph adapter]
    O --> M[Test identity and project mapping]
    G --> P[Selection policy and execution plan]
    C --> P
    M --> P
    P --> R[.NET test runner adapter]
    P --> V[Result and diagnostic model]
    R --> V
    V --> D[Rich / Plain / JSON renderers]
~~~

Recommended domain concepts (names are guidance):

- RepositoryContext: worktree root, resolved Git identity, checkout state and tool versions.
- ComparisonScope: base ref and resolved SHA, target mode, target SHA and whether working-tree changes are included.
- ChangeSet: normalized changed paths and statuses, previous paths for renames, untracked paths, completeness and diagnostics.
- ImpactEvidence: affected production/test files or symbols, available paths through the graph, index status, provider version and completeness limitations.
- TestProject / TestIdentity: owning project, target framework, runner and verified class identifier.
- SelectionDecision: explicit selective/full-project/full-suite/no-relevant-change/failure outcome and reasons.
- ExecutionPlan: deterministic project-level batches, test filters, configuration, target frameworks, evidence and fallbacks.
- ExecutionResult: child exit codes, actual reported counts (nullable when unavailable), test outcomes, phase durations and overall result.

Use a single analysis pipeline for analyze, run and shadow. Avoid duplicate discovery between planning and execution within one invocation. Result models should be immutable or clearly owned. Stable sorting and path normalization must make the result predictable across runs.

## 5. Public CLI contract

Keep initial commands deliberately limited to analyze, run and doctor. Use the stable System.CommandLine API and built-in parsing, help and validation. Do not duplicate CodeGraph init/sync/status as public commands.

### 5.1 analyze

Determine affected tests and produce the selection plan without building or executing tests.

~~~bash
gm-impact analyze
gm-impact analyze --base origin/main
gm-impact analyze --base origin/main --merge-base
gm-impact analyze --base abc123 --head def456
gm-impact analyze --path ./repo --format json
gm-impact analyze --verbose
~~~

Report comparison scope, changed files, affected production files, affected test files, mapped classes, affected projects, selection reasons, fallback decisions, CodeGraph index status, warnings and analysis durations. Include the executable plan where meaningful; never imply a test was executed. No implicit test assembly build for test discovery.

### 5.2 run

Analyze and execute the resulting plan.

~~~bash
gm-impact run
gm-impact run --base origin/main
gm-impact run --base origin/main --merge-base
gm-impact run --dry-run
gm-impact run --shadow
gm-impact run --all
gm-impact run --configuration Release
gm-impact run --format json
~~~

- --dry-run: output the plan, execute no tests, and clearly label results as planned.
- --shadow: compute the proposed selective plan, execute the full suite, compare the failing test identities with the proposed selection when possible, report misses and unknown attribution. Never label a shadow run as evidence that all excluded tests are safe merely because the suite passed.
- --all: bypass selective analysis; execute the entire discoverable test scope. CodeGraph is not a prerequisite for this mode.
- --configuration: select the .NET build configuration; document the default and do not override SDK behaviour unexpectedly.

Reject incompatible combinations (for example --all and --shadow). Define whether --dry-run can preview --all; if supported it must still execute no tests. Do not allow a failed analysis to become a successful zero-test run.

### 5.3 doctor

~~~bash
gm-impact doctor
gm-impact doctor --format json
gm-impact doctor --verbose
~~~

Check Git installation, repository/worktree discovery, SDK availability and selection (including global.json), CodeGraph version and supported capabilities, index availability/compatibility where observable without mutation, test project discovery, supported test runner(s), relevant configuration and Git history availability. Provide actionable remediation and distinguish missing prerequisites from unknown capabilities. Never automatically install dependencies or mutate repository/index state in doctor.

### 5.4 Global/shared options

| Option | Meaning |
|---|---|
| --path | Repository directory; default current directory, resolve actual worktree root. |
| --base | Baseline Git revision. |
| --head | Explicit committed target revision; requires a baseline. |
| --merge-base | Resolve common ancestor for comparison; requires a baseline. |
| --depth | Provider traversal depth, only if supported; never silently truncate safely required paths. |
| --format auto\|rich\|plain\|json | Presentation only; auto default. |
| --verbose | More diagnostics and evidence; no change in selection. |
| --quiet | Suppress nonessential progress/messages; preserve outcome, warnings and errors. |
| --no-color | Disable colour without changing selection or format contract. |
| --help | Standard help. |
| --version | GitVersion-derived version. |

Apply options only where meaningful. Specify precedence for format, quiet, verbose and environment settings. Reject conflicting verbosity switches or document a clear precedence. JSON stdout contract must survive --quiet and --verbose. No interactive prompts. Avoid a separate --ai switch: plain/json already cover automation.

## 6. Git comparison semantics

Git is the authority for changed paths. Use the installed Git executable, not a new Git library unless demonstrably necessary.

| Invocation | Baseline | Target |
|---|---|---|
| analyze/run without base | HEAD | Current working tree, including staged, unstaged and relevant untracked changes |
| --base B | Resolved B | Current working tree including changes since B |
| --base B --head H | Resolved B | Committed tree H only |
| --base B --merge-base | merge-base(B, HEAD) | Current working tree |
| --base B --head H --merge-base | merge-base(B, H) | Committed tree H only |

Resolve refs once to immutable commit IDs. Validate repository identity and protect command arguments from revision/option injection. Use machine-readable NUL-delimited Git formats (e.g. name-status -z plus ls-files --others --exclude-standard -z; verify actual command behavior). Preserve spaces, Unicode and platform path semantics; correctly parse rename/copy records and both old/new paths. Reject or fall back for paths that cannot be represented in the provider's input protocol (including newline-delimited limitations). Use repository-relative canonical paths and boundary-aware validation, not string prefix tests. Do not traverse symlinks outside the repository as source.

Support detached HEAD, linked worktrees, staged/unstaged overlap, untracked files, file type changes, renamed/deleted files, mode changes, submodules, shallow clones and unborn HEAD with explicit documented conservative treatment. Track whether the change set is complete.

For explicit committed target H, the indexed checkout must actually correspond to H, with no relevant dirty/untracked overlay. Otherwise reject or use a documented safe fallback for the actual checkout without misrepresenting H. Never silently switch branches, reset, stash, fetch, create commits or change history. Never analyze a graph for a different tree and claim the selected tests correspond to H.

A deleted file or removed dependency may be absent from the current index; treat this as a loss of evidence unless an existing provider capability can prove the old impact. A baseline diff with missing commits, no merge base or unreadable source is not an empty diff.

In CI, a clean checkout and no explicit base does not prove the feature was tested. Require an explicit baseline for selective CI execution or use a safe full-suite policy. Distinguish previous pushed SHA from the last successfully tested SHA; failed, canceled or skipped test runs must not advance a trusted baseline. Avoid persistent baseline state in the initial core product; external orchestration can supply it.

Validate repository state before and after analysis/plan construction where practical. If concurrent edits invalidate the snapshot, retry a bounded number of times or broaden/fail; never claim precise results for an inconsistent snapshot.

## 7. CodeGraph integration and upstream verification

Multiple projects are called CodeGraph. First identify the exact implementation and version currently used by GrayMoon Engineering, using available local configuration/docs and actual upstream CLI. Do not confuse an MCP-only implementation or a differently named package with a CLI that happens to have an affected command.

Candidate reference from the design discussion: https://github.com/colbymchenry/codegraph and https://colbymchenry.github.io/codegraph/guides/affected-tests/. These references are candidates, not proof of identity or capability. Confirm the installed product, distribution, supported languages, executable path, version, help text, index format and license. If the chosen provider lacks the expected commands, report that blocker and evaluate existing supported impact operations before revising architecture.

Expected commands to investigate, not guaranteed contracts:

~~~bash
codegraph status
codegraph sync
codegraph affected --stdin --json
~~~

Check options for traversal depth, test filtering, changed-file input, JSON output and exit semantics. Verify whether test output is file-level, symbol-level, direct, transitive, filtered, truncated or heuristic. Do not infer completeness from successful exit or plausible JSON.

Pass normalized repository-relative changed paths to the provider using its supported structured input or safe argument protocol. Parse actual version-specific responses into typed adapter contracts. Unknown/incompatible required fields, invalid JSON, provider errors or incomplete/truncated results trigger conservative outcomes. Keep raw provider diagnostics bounded and separate from the user-facing JSON result.

### Index lifecycle

1. Identify worktree and index location using public supported mechanisms.
2. Determine compatibility and currentness using actual provider capabilities.
3. Reuse valid existing indexes.
4. Incrementally synchronize when needed; avoid redundant synchronization only when freshness is demonstrable.
5. Handle missing indexes via a documented initialization policy using existing provider commands or broader testing. Never install/download CodeGraph implicitly.
6. Validate again after synchronization where available; do not assume sync success implies semantic completeness.
7. Query impact; record provider version, status, duration and warnings.
8. On failure, apply policy rather than treating missing output as empty impact.

Support cold starts, stale/corrupt indexes, incompatible versions, timeouts, process interruption and concurrent access. Do not manipulate the provider's internal database schema. Do not assume an MCP daemon is present or synchronized. Use provider-supported locking if available; otherwise investigate safe coordination for concurrent invocations/worktrees. Never share incompatible index state across worktrees or serialize unrelated repositories unnecessarily.

### C# capability validation

File import dependencies are not necessarily semantic C# call/type dependencies. A C# using directive usually names a namespace rather than a source file. Same-namespace references need no using. Interface dispatch, dependency injection and runtime configuration can hide edges. Validate real provider behavior, not just mocks.

Produce a capability matrix with supported/partially supported/unsupported/unknown cases, reproducible fixture results, completeness evidence and required fallback. Cover:

| Scenario | Required evidence or conservative response |
|---|---|
| Direct call and transitive call chains | Reverse impact reaches relevant tests, including long paths. |
| Same-namespace and fully qualified types | References are recognized without reliance on imports alone. |
| Interfaces, virtual dispatch and DI | Relevant implementation/consumer tests are included, or widen scope. |
| Inheritance and extension methods | Related tests and inherited methods included, or widen scope. |
| Partial and generic types | Mapping across files/symbols is correct, or widen scope. |
| Global usings, generated code, reflection | Treat uncertainty conservatively; do not assume static completeness. |
| Shared fixtures and test helpers | Include all consumers or widen to full affected projects. |
| Project references / multi-targeting | Account for downstream test projects or widen scope. |
| Removed/renamed files and edges | Use verified baseline evidence if already available; otherwise fall back. |
| Traversal depth / graph cycles | Terminate safely and never equate a cutoff with complete impact. |

A fixed depth limit (even if it is the provider default) is not a sound guarantee. If completeness cannot be established, widen scope. Do not silently assume that unreported dynamic dependencies do not exist. Restrict selective execution to evidence-backed supported scenarios; report known limitations and do not expand the product into a graph engine.

## 8. Test project discovery and test identity mapping

Initial scope is xUnit, preferably class-level selection. Do not require attributes beyond existing framework constructs or modify tests.

Determine owning test projects through reliable project evidence rather than filenames or directory conventions alone. Consider linked Compile items, shared files, conditions, explicit includes/excludes, project references, solution membership, SDK defaults, central props and multiple TFMs. Never infer that a file belongs to only one project when evidence permits several.

Use existing CodeGraph symbol information if sufficient. Investigate reliable lightweight AOT-compatible mechanisms for extracting fully qualified class identities. Do not rely solely on fragile regular expressions or assume filename equals class name. Support multiple classes per file, nested/file-scoped namespaces, nested classes, partial classes, generic/inherited tests, Facts, Theories, parameterized cases, shared fixtures and multiple test projects.

Do not introduce Roslyn as a runtime dependency unless the need, performance and AOT feasibility are demonstrated. Do not silently invoke a build to enable identity mapping during analyze. When identity or ownership is ambiguous, widen to all tests in plausible projects; if those projects cannot be identified reliably, widen to full repository test scope. Unsupported project layouts should yield explicit diagnostics, not silently disappear.

Test counts are not class counts. Avoid expensive discovery solely to display totals. If actual selected/total case counts cannot be obtained reliably without a build or disproportionate overhead, report classes/projects and null/unavailable case counts. Show test counts from runner reports when available and explain scope/TFM.

## 9. Test execution

Use installed .NET SDK and actual supported runner. Distinguish VSTest and Microsoft.Testing.Platform (MTP); detection and filter syntax must be verified for the concrete project/framework/adapter versions. Do not assume dotnet test options or FullyQualifiedName expressions are portable across runners.

ExecutionPlan contains project, target framework(s), configuration, selection mode, class identities or runner-native filter, reason/evidence and fallback status. Group classes by project and framework where appropriate to minimize invocations. Ensure class filters do not accidentally match similarly prefixed names or exclude inherited/parameterized cases. Validate escaping of special filter characters and compare actual selected identities in fixture runs. Handle command-length limits via supported response files or batching; if safe representation is unavailable, use whole-project execution. Avoid unnecessary parallel builds and repeated restores, but never use stale binaries to improve timings.

Preserve normal .NET build and restore behavior. Do not enable --no-build or --no-restore without proof that outputs are valid for the current inputs. Capture machine-readable runner results where possible, using unique result paths and documented temporary files. Distinguish test failure, compilation failure, discovery failure, adapter/infrastructure failure, timeout and cancellation. Do not mask a first observed failure with a later fallback pass.

Unexpected zero discovered/executed tests after a nonempty plan is an error or fallback trigger, not success. Verify runner behavior for zero tests and missing filters. If a project is expected to contain tests but none execute in full mode, surface the failure/uncertainty explicitly. Preserve actual pass/fail/skip counts and child exit codes when available. Capture stdout/stderr concurrently to avoid deadlocks, support cancellation and terminate child process trees safely.

Shadow mode executes the full test suite once, compares failing identities with the proposed selection, records included/excluded/unknown attribution, and preserves the full suite result. Do not rerun selected tests unnecessarily. An observed missed failing test is a serious false-negative finding; absence of failures is not proof of selection soundness.

## 10. Conservative selection policy

Selection correctness takes priority over the number of skipped tests. Represent decisions explicitly:

| Outcome | Meaning |
|---|---|
| Selective | Evidence supports identified project/class filters within documented capabilities. |
| Full-project fallback | Affected scope is known but individual classes cannot be safely selected. |
| Full-suite fallback | Affected project scope cannot be reliably bounded. |
| Verified absence of relevant changes | Complete input and an explicit conservative rule justify no execution. |
| Analysis failure | No safe usable plan can be constructed; return nonzero for run when no safe fallback is possible. |

Combine risks by widening, not narrowing. A fallback for one project may coexist with selective batches elsewhere only when scope separation is demonstrably safe. Unknown scope always broadens repository-wide. Report per-project and overall selection status and reasons. Suggested machine-readable reason categories: provider-unavailable, index-stale, index-incompatible, incomplete-graph, traversal-cutoff, missing-git-history, deleted-dependency, unsupported-change, ambiguous-project, ambiguous-test-identity, zero-tests, runner-unsupported, snapshot-changed. Final names/schema must be documented.

Treat changes to project files, NuGet dependencies, package locks, project references, MSBuild props/targets, Directory.Build.props/targets, Directory.Packages.props, global.json, global usings, DI registration, runtime configuration, shared infrastructure, test infrastructure/fixtures, source generators, deleted/renamed production code, submodules, and unknown inputs conservatively. Non-code files may affect tests through runtime resources; do not categorically exclude based on extension alone. Use a narrow evidence-backed no-relevant-change policy; a provider returning an empty result never suffices.

A change to a test itself must not be excluded merely because the dependency graph does not connect it to production. Ensure direct changed test files and relevant shared test code are accounted for. New/untracked files may not be indexed correctly; verify or broaden.

If Git/CodeGraph fails, the index is stale, a mapping is unreliable, traversal is incomplete, tool times out or unsupported inputs exist, never silently skip. If full-suite discovery/execution is impossible, fail explicitly. Successful conservative fallback can return success when all fallback tests pass; still expose the fallback and its reason. Analysis-only output must clearly distinguish an actionable fallback plan from a verified selective plan or failure.

Before enabling selective testing by default for real repositories, validate provider capability and fixture behavior; recommend shadow mode for initial adoption. Full regression testing remains required by recommended final integration policy, and consumers must not weaken branch protections or CI gates.

## 11. Terminal presentation and automation contracts

Integrate Spectre.Console from the beginning. Use System.CommandLine exclusively for command parsing and Spectre.Console exclusively for presentation. Do not introduce Spectre.Console.Cli.

Implement separate RichOutputRenderer, PlainOutputRenderer and JsonOutputRenderer in CLI. Domain/Infrastructure produce typed phase events, diagnostics and results without console dependencies. Rendering must never change analysis, test execution or exit codes.

### Modes and precedence

- --format auto: default; use rich when attached to a suitable interactive terminal, plain when CI, stdout redirected, terminal unsupported or noninteractive.
- --format rich: request polished presentation; degrade gracefully when capabilities absent, no corrupt animations or escape sequences in redirected output.
- --format plain: compact text without ANSI escapes, animations, decorative Unicode or noisy banners; optimize AI agent token usage and CI logs.
- --format json: one valid versioned JSON document on stdout; all diagnostics and external process logs go to stderr. Use source-generated System.Text.Json.
- --quiet: suppress nonessential progress/messages, preserve outcome/fallback/errors; never remove required JSON fields.
- --verbose: additional diagnostic detail and selection evidence; never contaminate JSON stdout.
- --no-color and NO_COLOR environment variable: disable colour; respect terminal capabilities and standard conventions. No interactive prompts.

Define explicit precedence and test combinations; colour choice does not alter format semantics. Suppress live rendering when redirected or unsupported. Capture external output and coordinate rendering; do not let external Git/CodeGraph/.NET processes write arbitrary stdout during JSON or rich progress. Escape untrusted strings before Spectre.Console markup APIs, and sanitize control characters (including terminal escape sequences) in plain diagnostics. Bound log retention and stream/capture safely.

### Rich output

Professional, restrained colour palette, concise name/version, progress spinners/status, phase timings, summary tables, selection and execution results, clear fallback/warning/error states, actionable diagnostics. Green success, amber warning/fallback, red failure, neutral ordinary data and a consistent accent. Adapt to terminal width. Avoid large ASCII banners, unnecessary emojis and distracting animations. Do not invent percentages, progress, test counts or ETAs.

Illustrative terminal design (numbers are not measurements; analysis-only cannot claim discovered counts without evidence):

~~~text
GrayMoon.Impact v0.1.0
Test impact analysis

✓ Discovering Git changes          24 ms
✓ Synchronizing CodeGraph         182 ms
✓ Analyzing dependencies           86 ms
✓ Resolving affected tests         32 ms

Impact analysis
────────────────────────────────────────
Changed files                         12
Affected test files                    8
Affected test projects                 3
Selected test classes                 11
Selection                     Selective

Test execution
────────────────────────────────────────
Core.Tests                       84 / 84
Infrastructure.Tests             42 / 42
Integration.Tests                20 / 20

✓ All 146 selected tests passed

Analysis: 324 ms
Execution: 8.2 s
~~~

If a reliably known total is available (e.g. 4,280 tests) and selected count is 146, a bar and 3.4% selection / 96.6% fewer tests may be displayed; do not present this as time savings or compute it from mismatched class/case populations.

### Plain output

~~~text
changed_files=12
affected_projects=3
selected_classes=11
selection=selective
analysis_ms=324
tests_passed=146
tests_failed=0
result=success
~~~

Illustrative values only. Include baseline, target, selection/fallback reason and meaningful errors where relevant. Use compact stable labels, no repeated process chatter by default; use --verbose to inspect evidence.

### JSON output

Define a schema version and document additive vs breaking changes. Include tool version, comparison context, changed paths, provider evidence/status, selection decision, per-project plan, diagnostics, phase durations, actual runner results and outcome. Use null/omission conventions consistently for unknown counts. Stable deterministic ordering of collections. Do not duplicate large collections. Include fallback details even with --quiet.

Illustrative shape, not a frozen schema:

~~~json
{
  "schemaVersion": 1,
  "toolVersion": "0.1.0",
  "command": "analyze",
  "comparison": {
    "base": "origin/main",
    "baseCommit": "resolved-commit",
    "targetMode": "workingTree",
    "headCommit": "resolved-head"
  },
  "changedFiles": [
    { "path": "src/Core/Example.cs", "status": "modified" }
  ],
  "provider": {
    "name": "CodeGraph",
    "indexStatus": "synchronized"
  },
  "selection": {
    "mode": "selective",
    "projects": [
      {
        "path": "tests/Core.Tests/Core.Tests.csproj",
        "mode": "selective",
        "classes": ["Core.Tests.ExampleTests"]
      }
    ],
    "reasons": []
  },
  "timingsMs": { "analysis": 324 },
  "diagnostics": [],
  "execution": null,
  "outcome": "success"
}
~~~

On an accepted analyze/run/doctor invocation in JSON mode, including controlled failure, emit a valid result if possible. Define behavior for parser errors before output mode is established, cancellation and catastrophic termination. Never print a banner or concatenate multiple JSON objects. Do not promise JSON completion if the process is forcibly killed.

## 12. Exit codes and errors

Define a stable documented table. Proposed values (validate compatibility with System.CommandLine and runner integration):

| Code | Meaning |
|---|---|
| 0 | Successful analysis/doctor or successful execution, including explicit safe fallback; verified no relevant change where applicable |
| 1 | Test failure |
| 2 | Invalid command line |
| 3 | Missing required prerequisite / invalid environment |
| 4 | Build, runner or infrastructure failure |
| 5 | Analysis failure with no safe plan |
| 130 | Cancellation (document platform behavior) |

This is a proposed contract, not a requirement to relay raw child exit numbers unchanged. Preserve raw child exit codes in diagnostics/results while mapping to stable tool outcomes. Never obscure test/build failures. A dry run does not certify tests passed. Doctor checks may return a nonzero environment outcome even if the process itself ran successfully. Provide actionable diagnostics and no raw stack traces by default; verbose may include useful bounded technical context without leaking secrets.

## 13. Performance engineering

Optimize cold startup and repeated invocations by AI agents. Minimize external process calls, Git queries, filesystem traversal, parsing, allocations, test discovery, graph synchronization, build/restore repetition and logging. Reuse information within one invocation. No persistent caching beyond the provider's existing index without measurements justifying it.

Measure cold/warm CLI startup, Git discovery, CodeGraph status/sync/query, project/class mapping, planning, runner execution, peak memory, binary/package/install sizes. Compare cold/warm/restored indexes and AOT/managed builds. Record OS/architecture, SDK/provider versions, repository size, test/project count, runner and measurement methodology. Distinguish fewer selected tests from actual wall-clock savings (build and runner startup may dominate). Compare full suite vs selective vs shadow for representative changes; measure multiple trials rather than one flattering sample. Never fabricate results or set example timings as contractual performance targets.

## 14. Native AOT and .NET tool packaging

Use official .NET 10 RID-specific tool distribution where applicable. Verify current SDK properties and package layout rather than inventing a packaging convention.

Required identity:

~~~text
PackAsTool=true
PackageId=GrayMoon.Impact
ToolCommandName=gm-impact
~~~

These are the public/coordinating identity requirements; RID-specific packages may have SDK-defined IDs and metadata. Investigate supported SDK configuration for native binaries, RID packages and framework-dependent fallback. Installable tool experience must remain under the common public identity.

Investigate win-x64, win-arm64, linux-x64, linux-arm64, osx-arm64, osx-x64 on appropriate build infrastructure. Do not advertise unvalidated targets or assume Native AOT supports cross-OS compilation. Verify native toolchain prerequisites on each target. Run real publish builds, not only managed builds, and exercise installed native packages. Resolve trimming/AOT warnings rather than blanket suppression. Check all transitive dependencies, including System.CommandLine and Spectre.Console; use source-generated serialization and avoid reflection.

Compare Native AOT vs framework-dependent size, startup, peak memory, compatibility, deployment, maintenance and build complexity. Prefer AOT if it provides measurable benefit without sacrificing correctness. If disproportionate complexity or unsupported dependency prevents it, provide a working managed package and document why. Do not confuse a small managed package with a self-contained executable; explicitly document runtime/SDK prerequisites.

~~~bash
dotnet tool install --global GrayMoon.Impact
dotnet tool update --global GrayMoon.Impact
gm-impact --version
gm-impact doctor
gm-impact analyze
gm-impact run

# local manifest workflow
dotnet new tool-manifest
dotnet tool install GrayMoon.Impact
dotnet tool run gm-impact -- --version
~~~

Installation examples assume publication or a configured local package source. Validate local-source installation, local/global manifests, platform package selection, version output and actual command execution. Do not publish externally without explicit authorization.

## 15. GitVersion

Use GitVersion as the single source of semantic versioning. Inspect existing GrayMoon conventions where available. Include GitVersion.yml, a pinned compatible GitVersion.Tool in .config/dotnet-tools.json, global.json and documented local/CI version computation. Do not guess the version from old conventions; select a compatible pinned version and test it against the chosen configuration and SDK. Keep GitVersion build-time only, no runtime cost.

Derive package version, assembly/file version and informational version consistently (respect each format's constraints). Ensure gm-impact --version reports the calculated product version without relying on unsupported AOT reflection. Calculate once per CI run and distribute the same values to all RID-specific and coordinating packages. Supply full relevant Git history and tags in CI, handle detached HEAD appropriately, and avoid duplicate manual version properties. Document branch/tag behavior and test that package metadata, installed version and release artifacts match.

## 16. GitHub Actions — product build and release

Implement professional workflows for restore/build/unit/integration tests, cross-platform validation, GitVersion calculation, AOT publish, tool packaging, local-source installation smoke tests, executable smoke tests and artifact collection. Use appropriate native build hosts for supported targets. Compute version once; pass immutable version outputs to matrix jobs. Use pinned action versions or commits according to repository policy, minimal workflow permissions, explicit trusted release triggers and no secrets on untrusted PRs. Prefer standard mechanisms over bespoke scripts.

Verify the coordinating/RID package relationships. Where separate platform packages are required, publish the platform packages before the coordinating package; never expose an incomplete release intentionally. Validate installation from a local feed before release. Provide controlled NuGet publishing workflow gated by explicit authorization; do not publish externally during implementation. Preserve test failures as workflow failures and make artifacts available for investigation.

## 17. GitHub Actions — consumer integration and cache

The same gm-impact command must work on GitHub-hosted and self-hosted runners without GrayMoon or an AI/MCP server. Keep caching and trusted baseline orchestration outside core. A reusable Action wrapper may be included only if it is thin, calls the CLI and has demonstrable value; no duplicate selection logic.

Recommended policy:

- During feature-branch development, use explicit baseline and affected tests after shadow validation.
- During initial adoption, run shadow mode and collect selection/failure attribution and timings.
- Final integration/merge gates run all tests, retaining existing protections.
- A cache miss, corruption, incompatible index or history gap must never make tests disappear.

~~~bash
gm-impact analyze --base <baseline-sha> --format json
gm-impact run --base <baseline-sha> --format plain
gm-impact run --base <baseline-sha> --shadow
gm-impact run --all --format plain
~~~

For pushes, use a trusted last-successfully-tested baseline when available or a conservative comparison against the branch base. Do not assume the previous push passed. For PRs, decide whether the checkout is the merge ref or head ref and compare the actual tested tree against the intended base/merge base. Document fetch-depth/history/tag requirements and avoid silently testing the wrong revision. A force push or missing/nonancestor baseline needs explicit handling. Only external orchestration should advance the baseline after verified successful execution for the intended scope.

### CodeGraph index cache

GitHub Actions runners can restore immutable cached index snapshots; self-hosted runners may retain compatible state. Verify the real provider's index directory, format, portability and synchronization semantics across checkout paths, runners, branches, operating systems, architectures, worktrees and provider versions. Do not assume portability or archive a live inconsistent database. Restore/save only supported index contents; validate after restore.

Suggested key shape (adapt to actual provider):

~~~text
impact-codegraph-{os}-{arch}-{provider-version}-{index-format-or-config}-{repo-id}-{commit-sha}
~~~

Use compatible restore prefixes, not unsafe cross-version restores. A feature branch may use a compatible default-branch cache when GitHub cache scope permits. Keys are immutable; save under a new revision key, avoid unnecessary writes for identical keys, respect quotas/retention and measure archive/transfer costs. Do not cache credentials, secrets or unrelated repository content; consider fork/PR cache trust boundaries. Self-hosted indexes must be isolated by repository/worktree and trusted scope; concurrent runs need safe coordination. No correctness dependence on cache retention or cache hit. Reindex via supported provider mechanism when practical, otherwise full fallback.

Provide a concrete consumer workflow example after actual provider paths/commands are verified. It should include checkout with appropriate history, SDK setup, tool installation from an authorized package source, CodeGraph setup, compatible cache restore, explicit baseline selection, gm-impact invocation, safe result/cache handling and full-suite integration gate. Pin dependencies and retain least privilege. Do not fabricate a working YAML workflow before prerequisites are known.

## 18. AI-driven development

Prefer short deterministic commands rather than asking an agent to manually trace dependencies or enumerate thousands of tests.

~~~bash
gm-impact analyze --format json
gm-impact run --format plain
gm-impact run --base origin/main --format plain
gm-impact run --all --format plain
~~~

Recommend working-tree analysis for fast edit/test iterations and explicit feature baseline before commits/PRs. Plain output minimizes tokens; JSON supports structured reasoning; rich output is for humans. Document how agents interpret fallback, failures, dry run and no relevant changes. Agents must not treat a successful analyze as tests passed. No harness-specific plugin in core; GrayMoon.Engineering/Claude Code/Cursor/Codex integration may be separate consumers.

## 19. Security and operational robustness

Treat repository paths, Git data, provider output, runner output and configuration as untrusted. Use ProcessStartInfo.ArgumentList or equivalent structured arguments, no shell interpolation. Prevent option/revision injection, path traversal, terminal markup injection, malformed/oversized JSON, uncontrolled execution and unbounded output. Bound timeouts and log capture; avoid deadlocks and dispose streams/processes. Terminate child trees on cancellation. Validate provider version and executable resolution; do not auto-install or download tools. Avoid logging secrets, environment variables or credentials.

Running dotnet test executes repository-controlled code and builds; document trusted checkout/CI isolation expectations. Do not add network telemetry or transmit source to external services. Normal analysis should require no network unless external prerequisite explicitly does. Preserve working tree except documented provider index and normal build/test outputs; temporary result files should be isolated, cleaned appropriately and never overwrite user files. Do not automatically commit, change branches or alter Git history. Avoid exposing repository-private absolute paths unnecessarily in logs/contracts.

## 20. Automated testing and validation

Use xUnit and TDD. Unit tests alone are insufficient. Create realistic small fixture repositories with interconnected .NET projects and controlled source changes causing known failing tests. Use actual Git and CodeGraph binaries in integration tests; mocked responses are only for deterministic adapter/failure cases. Test real packaged managed and native executables.

| Area | Required scenarios |
|---|---|
| Git | Staged/unstaged/untracked, duplicate paths, clean tree, explicit refs, branch comparison, merge base, detached HEAD, linked worktree, rename/delete, unusual paths, shallow/missing history, dirty explicit target, concurrent change. |
| CodeGraph | Real upstream capability/version/JSON, cold/warm/sync, stale/corrupt/incompatible/missing index, timeout, malformed/empty output, incomplete traversal, cycles, removed dependency, concurrent access and unsupported C# scenarios. |
| Test mapping | File-scoped/nested namespace, multiple classes/file, filename mismatch, partial/nested classes, Facts/Theories, inherited tests, shared fixtures, linked files, project refs, multi-targeting, ambiguous identity/ownership. |
| Runner | VSTest and MTP actual filtering, parameterized/inherited cases, prefix collisions, escaping, long command line, full project/suite, zero tests, failed build, failed test, cancellation, result parsing. |
| Safety policy | Unknown changes, provider missing, index stale, missing history, config/package changes, deleted edges, partial selection, scope widening, no-relevant-change rule, failure not converted to success. |
| Presentation | Auto/rich/plain/JSON, quiet/verbose, NO_COLOR, redirects, CI, escaping external strings/control sequences, stdout/stderr separation, unknown counts, identical outcomes/exit codes. |
| Packaging | GitVersion consistency, local/global tool install, manifest, version/help, actual Native AOT binary, RID/package selection, managed fallback where applicable. |
| Performance | Cold/warm startup, index restore/sync/reindex, process count, memory/size, analysis vs full/selective execution timings. |

For false-negative validation, create known failing tests whose dependency crosses direct calls, multiple files, same namespace, interfaces, fixtures, project references and long traversal paths. Compare proposed plan with full-suite failing identities. Include intentional graph incompleteness and verify fallback, not merely success. Track cases where failing identity cannot be attributed. No claim of soundness across arbitrary repositories from passing fixtures.

Validate real CI packaging on available platforms; explicitly list platforms not run. Test that --all succeeds without CodeGraph where other prerequisites are present. Test that doctor and analyze do not perform a target build, and that dry-run never runs tests.

## 21. Documentation deliverables

Professional README: purpose, installation/update/local manifest, prerequisites, platforms, commands/examples, human/agent workflows, Git comparisons, CodeGraph integration and exact upstream/version, index lifecycle, consumer CI/cache guidance, selection methodology, fallback policy, known limitations, actual performance measurements, development/contribution. Include representative rich/plain/JSON output, schema contract, exit-code contract and short architecture docs/ADRs for material decisions.

Document a reproducible capability matrix, test fixture methodology, packaging strategy and real benchmark methodology. Separate verified behavior, assumptions, unsupported cases and future ideas. Keep documentation proportionate. Do not include private repository names or source in public examples.

## 22. Authoritative references to consult

Verify the current documentation and actual upstream implementations during engineering. URLs are starting points, not claims of compatibility:

- .NET RID-specific tools: https://learn.microsoft.com/en-us/dotnet/core/tools/rid-specific-tools
- Native AOT: https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/
- System.CommandLine: https://learn.microsoft.com/en-us/dotnet/standard/commandline/
- Spectre.Console: https://spectreconsole.net/
- Spectre.Console source: https://github.com/spectreconsole/spectre.console
- GitVersion: https://gitversion.net/
- Selective .NET tests: https://learn.microsoft.com/en-us/dotnet/core/testing/selective-unit-tests
- dotnet test: https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test
- GitHub Actions caching: https://docs.github.com/en/actions/using-workflows/caching-dependencies-to-speed-up-workflows
- Candidate CodeGraph upstream: https://github.com/colbymchenry/codegraph
- Candidate affected-tests guide: https://colbymchenry.github.io/codegraph/guides/affected-tests/
- Git diff: https://git-scm.com/docs/git-diff

Confirm the CodeGraph upstream matches GrayMoon Engineering before relying on its APIs. Validate current stable package versions, AOT compatibility, runner filters and packaging against actual builds. Do not rely on assumed syntax or outdated documentation.

## 23. Engineering execution process

### Stage 1 — Principal Architect

Inspect repository and technology constraints. Establish provider identity and real C# capabilities first; select minimal architecture, Git semantics, conservative policy, mapping and runner strategy, AOT feasibility, packaging and versioning. Record significant decisions and blockers without excessive upfront documentation.

### Stage 2 — Senior Engineer

Implement working slices: process/Git discovery, provider adapter and real fixtures, project/class mapping, conservative planner, execution, CLI and output, packaging/versioning, CI, documentation. Continuously build/test. Validate real provider early and exercise native builds before finalizing dependencies. Measure actual performance. Use shadow analysis to validate against full tests. Do not stop at mock integrations.

### Stage 3 — Critical Engineering Reviewer

Actively seek false-negative selections, stale/wrong-tree index use, deleted edges, invalid filters, missing projects, zero-test false success, runner mismatch, race conditions, child leaks, path/terminal injection, unsafe caches, CI errors, inaccurate version/packaging, AOT warnings, overengineering and misleading statistics. Fix defects, repeat validation after significant changes, and distinguish unavoidable limitations from bugs. Do not optimize away correctness.

## 24. Definition of done

- Working solution builds; xUnit unit and integration tests pass on available infrastructure.
- Public package identity GrayMoon.Impact and command gm-impact; local package installation proven.
- GitVersion controls product/package/assembly version consistently.
- analyze, run and doctor work using System.CommandLine; help/version/options documented.
- Rich Spectre.Console output, plain token-efficient output and clean versioned JSON all work with identical semantics.
- Actual CodeGraph integration and C# capability matrix validated; unsupported/unknown cases use conservative fallback.
- Affected existing xUnit tests selected and executed in demonstrated supported scenarios without rewriting production/tests or adding traits.
- Git working-tree/commit/worktree semantics, safe fallbacks, zero-test checks, shadow and --all validated.
- Native AOT tested on available supported targets, or evidence-based managed alternative implemented/documented.
- Build/release workflows and consumer CI/cache documentation delivered; no external publication without authorization.
- README, architecture, schema, exit codes, limitations, installation and usage complete.
- Actual startup, size, memory and analysis/execution benchmarks available or explicitly marked blocked with reason.
- Critical review completed, found defects addressed and remaining risks documented.

Do not claim unexecuted tests, unavailable platforms, unverified integrations or hypothetical metrics passed. If CodeGraph cannot establish useful selective behavior, state this prominently; a full-suite fallback is not evidence of selective test impact success.

## 25. Final engineering report

Provide concise but comprehensive implementation summary: final architecture, commands, decisions, verified CodeGraph version/capabilities, test mapping/runner support, selection accuracy findings including false negatives/unknowns, native vs managed compatibility, package and binary sizes, startup and analysis measurements, actual automated test and package-install results, validated platforms, CI status, known limitations, unresolved risks, build/install instructions and next steps. Distinguish verified results from assumptions and unavailable tests.

## 26. Open decisions and explicit guardrails

The original design intentionally delegates these to the implementing engineer subject to evidence:

- Exact CodeGraph product/version and C# graph capability; biggest feasibility risk.
- Lightweight reliable test identity/project mapping and runner-specific filtering.
- Exact stable package versions and GitVersion configuration compatible with SDK and existing conventions.
- Native AOT vs managed deployment after measurement; supported RID set.
- Provider cache portability and performance benefit; safe synchronization/concurrency.
- Exact JSON schema, exit-code mapping and output option precedence.
- Whether a thin reusable Action wrapper is worth maintaining.
- Licence if repository lacks one.

Do not interpret open decisions as authorization to expand into another graph engine or weaken conservative behavior. Record deviations and rationale.

## Final principle

GrayMoon.Impact should become an exceptionally fast, reliable developer tool without requiring artificial intelligence to determine which tests should execute. Its intelligence comes from deterministic dependency evidence, professional orchestration and conservative engineering decisions.

Reuse existing capabilities. Keep the implementation lightweight. Measure before optimizing. Never sacrifice correctness merely to skip more tests. Build a product developers, autonomous AI agents and CI pipelines can confidently use every day.
