# GrayMoon.Dependencies and workspace-aware GrayMoon.Impact

Date: 2026-12-29. Status: proposed follow-up design and implementation plan. Documentation only. The owner has agreed the architectural direction in conversation; this document is not an approval to start coding, create a product repository, publish a package, alter workspace membership, or merge the existing Impact PR. Review the exact scope before implementation.

## 1. Decision and scope

Replace the earlier GrayMoon-generated dependency snapshot proposal with a shared read-only NuGet dependency engine, provisionally named `GrayMoon.Dependencies`. GrayMoon and GrayMoon.Impact consume the same library. Each application owns its persistence independently. Impact alone owns `.graymoon/impact/dependencies.json`, a local dependency cache that it can regenerate without GrayMoon. GrayMoon never writes, refreshes, monitors or synchronises that cache. No database access from Impact, SQL views, exporter service, shared snapshot writer or mandatory GrayMoon API/MCP dependency.

Remove experimental CodeGraph/class-level test selection from Impact entirely. GrayMoon's independent CodeGraph use for source exploration, visualisation and agent navigation is unchanged. Do not replace it with another source index in this work. Production selection is project/package-level.

The shared library describes dependency topology. Impact evaluates current project membership and test dependencies, selects verification work and runs it. GrayMoon orchestrates Git worktrees, versions, package publication, integration and authorisation. Targeted tests accelerate the development loop; they do not replace required full CI or integration gates.

This document supersedes the future architecture in GrayMoon.Impact `docs/design/workspace-aware-impact.md` at 1296f31b46711b2f768765224b7cfa1f2e8db128. It does not rewrite the original workspace `docs/engineering/work-items/graymoon-impact/` specifications, approvals, completed task evidence or handoff. Those are historical records of the existing implementation. The new scope needs its own engineering review and approval.

### Evidence and baseline

- GrayMoon main at 53b40148844646645a0db422ffd3662d1695a697: Worker CsProjFileParser, CentralPackageVersions, ProjectPackagingResolver, CsProjFileService; App WorkspaceProjectRepository.Merge.cs (PackageTargetIndex), DependencyStats.cs, feature persistence documentation. The former engineering branch was unavailable.
- GrayMoon.Impact branch graymoon-impact at e20618dec500bb80e390bca201e18ddb257ea611; previous follow-up proposal 1296f31b46711b2f768765224b7cfa1f2e8db128.
- GrayMoon.Workspace main at 82ea170306348366a6748152d732312eedd65ac9: original graymoon-impact work item and approval records.
- Impact docs/evidence/selection.md: 30 class-level analyses narrowed none beyond project-level selection; median 42 s, maximum 337 s; CodeGraph queried twice. docs/evidence/roslyn-research.md: measured initial index 10-30 min, sync 142/419 s for 221/429 changes on a busy machine. Historical evidence, not universal performance guarantees.
- Static source review only; no new builds, regression reproductions, extraction measurements or tests. Reconfirm current source before implementation. Confirm plausible defects by failing regression tests before fixing them.

## 2. Target architecture

```mermaid
flowchart TB
    GM[GrayMoon App and Worker] --> LIB[GrayMoon.Dependencies NuGet]
    IMP[GrayMoon.Impact CLI and Core] --> LIB
    LIB --> STATIC[Read-only static project and package graph]
    GM --> DB[(GrayMoon SQLite)]
    IMP --> CACHE[.graymoon/impact/dependencies.json]
    IMP --> EVAL[Git and evaluated MSBuild / NuGet]
    EVAL --> RUN[VSTest and TRX verification]
    GM -. optional explicit context .-> IMP
```

| Concern | Owner |
|---|---|
| Read project XML, central versions, selected props/targets/imports | GrayMoon.Dependencies |
| Declared project references, package identities and potential package relationships | GrayMoon.Dependencies |
| Pure package producer matching, ambiguity, graph traversal and dependency levels | GrayMoon.Dependencies |
| Parse diagnostics and deterministic input fingerprint primitives | GrayMoon.Dependencies |
| Git-aware inventory, checkout access and workspace root resolution | Host adapter; shared pure discovery helpers where appropriate |
| Generated packages, custom edges, context state, version-file interpretation and version rules | GrayMoon; pass explicit typed inputs to the shared engine |
| SQLite persistence, file rewriting, Git operations and orchestration | GrayMoon |
| JSON cache format, atomic persistence, freshness and invalidation | GrayMoon.Impact |
| Evaluated MSBuild graph, file ownership, resolved NuGet assets, change detection and test evidence | GrayMoon.Impact |
| Build/publish/propagate package versions, add feature members, PR integration | GrayMoon or user's own workflow |

Shared computation, independent persistence. The library never reads GrayMoon's database, writes a cache, changes a project, restores, builds, publishes or runs tests. Neither application references the other. A graph is a description, not a grant of execution authority.

Impact stays a framework-dependent .NET tool (package GrayMoon.Impact, executable gm-impact), retaining GitVersion, System.CommandLine, Spectre.Console, source-generated JSON, VSTest/TRX and standalone operation. The library must be trimming and Native AOT compatible because GrayMoon.Worker is published as Native AOT. No Microsoft.Build runtime dependency in the shared library. Do not move evaluated discovery out of Impact initially.

## 3. New library: GrayMoon.Dependencies

Proposed independent repository Jandini/GrayMoon.Dependencies, NuGet package ID and assembly GrayMoon.Dependencies. Start with net10.0 to match existing consumers, nullable, implicit usings, deterministic builds, IsAotCompatible, trim/AOT warnings as errors, GitVersion 5.12.* and independent versioning. Do not multi-target speculatively. Use existing GrayMoon package release conventions where applicable; verify trusted publishing, exact package pins and local package installation before switching consumers. No circular package references or cross-repository ProjectReference. Repository creation and publication require the usual owner approval.

One production library and one test project are enough initially.

```text
GrayMoon.Dependencies/
  GrayMoon.Dependencies.slnx
  Directory.Build.props
  GitVersion.yml
  src/
    GrayMoon.Dependencies/
      Models/
      Discovery/
      Parsing/
      Packaging/
      Resolution/
      Graph/
      Fingerprints/
    GrayMoon.Dependencies.Tests/
  docs/
  .github/workflows/
```

No mandatory dependency on GrayMoon.Common, Abstractions, Worker, App, EF Core, SQLite, logging infrastructure, LibGit2Sharp, Node or MSBuild. Prefer BCL XML/file/collection primitives. Use diagnostic results instead of requiring a logging framework or silently returning empty data. Hosts translate diagnostics into logs. Keep APIs small, immutable, cancellation-aware and deterministic. Do not add abstractions without a concrete need.

### 3.1 Extraction map

| Existing source | Extract | Leave with host |
|---|---|---|
| Worker/Services/CsProjFileParser.cs | Read-only parsing, declared reference and classification facts | UpdateAsync, version-pattern matching/rewrite |
| Worker/Services/CentralPackageVersions.cs | Nearest central file lookup and read | Byte-preserving UpdateAsync and write lease |
| Worker/Services/ProjectPackagingResolver.cs | Bounded import traversal and packaging property observations | Worker-specific path/access policy |
| Worker/Services/CsProjFileService.cs | Pure inventory filtering helpers where reusable | Git-ignore session, manifest membership, repository access/leases, logging and file updates |
| App/Repositories/WorkspaceProjectRepository.Merge.cs | PackageTargetIndex matching and ambiguity rules | EF entities, row identities, reconciliation, transactions |
| App/Repositories/WorkspaceProjectRepository.DependencyStats.cs | Pure graph projection, deduplication, level/traversal algorithms | Context selection, effective versions, persistence, workspace-role ordering policy |
| App/Repositories/WorkspaceProjectRepository.GeneratedPackages.cs and custom/file-token edges | Generic explicit producer and edge inputs | Interpretation of version-file configuration and creation of host-specific facts |

Preserve existing behaviour through characterization tests before improving it. Worker currently discovers .csproj; Impact supports .csproj/.fsproj/.vbproj. Extraction must not narrow Impact's inventory. Existing GrayMoon package classification (explicit IsPackable true or PackageId unless false; executable/test/service precedence) is a product policy, not complete SDK packability semantics. Model classification and packaging as separate facts; GrayMoon retains its policy and Impact can enrich it from evaluated SDK packability, tool and aggregate outputs.

Physical producers win over generated rows of the same package ID for the existing GrayMoon matching policy; multiple physical producers are ambiguous, not silently resolved by name. Package IDs are ordinal case-insensitive. Project identity is repository identity plus canonical repository-relative path, not display name. Keep unresolved candidate producers and their provenance; Impact must treat ambiguity conservatively. GrayMoon's one-based dependency levels and forced top workspace-role repository are host policies, not generic graph rules. Cycles must be diagnosed and never represented as valid acyclic ordering.

### 3.2 Proposed public model

Names are illustrative and to be confirmed during design review. Keep the public contract based on inputs and results rather than database entities or service locators.

```csharp
public interface IProjectMetadataReader
{
    ProjectDiscoveryResult Read(
        RepositoryInput repository,
        CancellationToken cancellationToken = default);
}

public static class DependencyGraphBuilder
{
    public static DependencyGraph Build(DependencyGraphInput input);
}
```

RepositoryInput identifies an authorised checkout root, stable repository key, known project inventory or an inventory provider, and repository boundary rules. No Git mutations or hidden global state. A host may provide a pre-existing Git-aware inventory rather than forcing the library to enumerate it again. A repository key is opaque to the library; standalone Impact can use a deterministic identity based on relative checkout location within the explicit workspace, while GrayMoon can use its own persistent identity.

Results include physical projects, declared reference facts, package producer facts, imported inputs, unresolved conditions and diagnostics. Graph input combines those facts with optional explicitly declared producers/edges. Output contains project and repository nodes, consumer-to-producer edges with package identities and provenance, ambiguities, unknown inputs, strongly connected components/cycles, deterministic topological groups when possible, and reverse closure. No serialized transitive closure is needed. Graph edges distinguish ProjectReference, PackageReference, explicit custom dependencies and unresolved potential relationships.

A missing/malformed/inaccessible project, unsupported import or unresolved package property must be represented as incomplete, not indistinguishable from a project with no dependencies. Record the input path and reason. Separate the accuracy of declared topology from actual resolved NuGet closure and evaluated build semantics. A successful parse is not evidence of a successful restore or complete graph.

### 3.3 Static discovery limits

The current parser handles simple XML PackageReference, nearest central package file, selected packaging properties and bounded literal imports. It does not evaluate arbitrary MSBuild conditions, property expressions, SDK defaults, NuGet imports, items, transitive resolution, source-file ownership or the full ProjectReference graph.

Add declared ProjectReference parsing, typed version facts, conditional/import diagnostics and relevant input inventory to the library. Preserve all potential branches conservatively where safe; never interpret an unsupported condition as false. Recognise nearest Directory.Build.props, Directory.Build.targets, Directory.Packages.props and supported parent import patterns; detect unsupported imports, property functions, globbing, Update/Remove semantics, duplicate IDs, VersionOverride, global properties and external inputs. DTD processing and external entity resolution are prohibited. Use bounded reads and safe canonical paths. Do not implement an MSBuild interpreter. Explicitly identify cases requiring evaluation.

GrayMoon can use the static projection for its existing orchestration model and report uncertainties. Impact must enrich insufficient facts using evaluated MSBuild and fresh NuGet assets or widen its plan. No static-only fast path may exclude a potentially affected test merely because a relationship was unsupported. For complicated build/pack inputs the safe result may be broad selection or an incomplete analysis.

## 4. GrayMoon integration and extraction rollout

1. Characterise current Worker parser and App package matching/level rules, including central management, generated producers, ambiguous identities, duplicate project names, custom/version-file edges, context scoping, missing and cyclic dependencies.
2. Move only shared read-only logic into the new package. Keep GrayMoon's public Worker messages and DB entity shapes stable unless a concrete additional field is necessary; translate library DTOs at the host boundary.
3. Reference a pinned package version in Worker and App as appropriate. Migrate current callers and remove duplicate implementations rather than keeping two production parsers. Preserve file-rewriting behavior, repository leases, Worker-local path rules, existing Git-ignore semantics, read-only repository behavior and context-scoped persistence.
4. Compare the old and new topology, package identity and level results on representative workspaces using synthetic fixtures and local private validation. Investigate every divergence. Validate Worker AOT publication with analyzers and run App/Worker regression tests before release.
5. Introduce richer metadata and diagnostics deliberately after parity, without making a compatibility claim for unsupported MSBuild semantics. Avoid a DB schema change unless necessary for a defined product capability.

GrayMoon remains authoritative for membership, custom edges, generated package configuration and effective versions. It does not export a dependency graph for Impact, start a cache refresh job, or monitor Impact's files. Existing GrayMoon sync and dependency orchestration continue normally. No need for a new MCP endpoint in the initial extraction.

If a GrayMoon-managed feature invokes Impact, it can supply explicit context metadata through command parameters or a narrowly scoped context input, without exporting topology. The metadata can include intended repository identities, actual member checkout paths, unavailable members, base commits, read-only restrictions, explicit custom edges, configured package producers and intended resolved package versions. If it is absent, Impact behaves as a standalone tool; it cannot claim to know missing feature members or host-only custom dependencies. Do not infer authority from a UI-selected context or scan the primary workspace as though it were a feature.

## 5. Impact-owned dependencies.json

### 5.1 Ownership and location

Default workspace cache: `.graymoon/impact/dependencies.json` relative to the explicitly resolved workspace or feature root. Standalone single-repository use can avoid the multi-repository cache entirely or store it under the repository root when requested. Each feature/worktree context has its own cache. A GrayMoon application never writes it; there is no coordination with SQLite or shared manifest persistence.

Cache is local/generated, not a public interchange API or source of truth. Use gitignore or an appropriate local exclusion without rewriting the user's tracked ignore configuration without approval. If the location cannot be excluded or written safely, run read-only/in-memory and report persistence unavailable. Cache data is replaceable, not an authoritative workspace configuration. The library provides pure graph models; Impact owns its own DTOs, serialisation, cache schema, migration/invalidation policy and lifecycle. Use System.Text.Json source generation; no runtime schema downloads. No secret-bearing URLs, tokens, environment values, absolute home paths or private metadata in reports intended for public sharing.

Example abbreviated cache (illustrative IDs and hashes; actual digests are full SHA-256):

```json
{
  "schemaVersion": 1,
  "engineVersion": "0.1.0",
  "inventoryFingerprint": "sha256:...",
  "repositories": [
    {
      "id": "compression",
      "path": "Example.Compression",
      "scanStatus": "complete",
      "dependencyInputs": {
        "algorithm": "sha256-v1",
        "digest": "...",
        "complete": true
      },
      "projects": [
        {
          "path": "src/Example.Compression/Example.Compression.csproj",
          "packageId": "Example.Compression",
          "projectReferences": [],
          "packageReferences": []
        }
      ]
    },
    {
      "id": "documents",
      "path": "Example.Documents",
      "scanStatus": "complete",
      "dependencyInputs": {
        "algorithm": "sha256-v1",
        "digest": "...",
        "complete": true
      },
      "projects": [
        {
          "path": "src/Example.Documents/Example.Documents.csproj",
          "packageId": "Example.Documents",
          "projectReferences": [],
          "packageReferences": [
            { "id": "Example.Compression", "declaredVersion": "1.2.0" }
          ]
        }
      ]
    }
  ],
  "dependencies": [
    {
      "consumer": "documents",
      "producer": "compression",
      "kind": "package",
      "packageId": "Example.Compression"
    }
  ],
  "diagnostics": []
}
```

Specify the exact schema and golden fixtures alongside implementation. Cache version or engine incompatibility is a cache miss, not a reason to exclude tests. Validate all fields, size/depth/counts, IDs, graph endpoints, path traversal, canonical containment and symlink/reparse-point boundaries. Never execute arbitrary commands from JSON. Do not trust a cache alone to choose executable paths, feature membership, actual package versions or comparison baselines. Explicit context metadata is an input, not owned or overwritten by the cache.

### 5.2 Inventory and refresh

Resolve an explicit scope and root before reading the cache. Discover repository roots from an explicit inventory or bounded local Git-aware enumeration of the selected workspace, respecting nested Git repositories, submodules, worktree .git files, ignores, root repository role and symlink boundaries. Avoid treating a workspace root's child repos as root-owned projects. Do not recursively scan unrelated home directories or automatically clone missing repositories. Discover additions/removals and distinguish unavailable from absent. Without a supplied complete inventory, state the actual discovery scope rather than asserting that every intended repository is known.

On invocation, load and validate existing cached facts, then validate the current inventory and dependency inputs. Reuse only current complete per-repository facts. Re-read changed or missing facts; rebuild graph matching and edges across the full known inventory because a changed package identity or new consumer may change previously unchanged edges. A pure rebuild from cached facts is inexpensive. Unavailable members supplied by the host stay in the potential impact set; never drop them because a directory is absent. Do not borrow a checkout or graph from a different feature to mark verification complete.

Use deterministic fingerprints over the path inventory and contents of dependency-affecting files. Include project files, relevant props/targets and supported imports, central package files, NuGet configuration, global.json, solution filters where used, and additions/removals. Separate static-input fingerprint from evaluated graph cache keys (SDK, configuration, target framework, RID, relevant global properties, environment and restore inputs). Use length-delimited canonical paths and SHA-256. Detect out-of-root, ignored/generated inputs, unresolved imports and conditions; if the scope cannot be enumerated, mark it incomplete and evaluate or broaden. HEAD, timestamps and GrayMoon StateRevision alone do not establish freshness. Ordinary implementation edits need not invalidate static topology, but live Git and evaluated file ownership still matter.

Impact writes cache atomically with same-directory temporary files, flush/close and replacement. Prevent older concurrent refreshes overwriting newer evidence using a short per-cache publication lock and revalidation; readers must never see partial JSON. Never hold a lock during tests. Cache failure or contention does not turn missing evidence into success. Clean temporary artifacts; avoid unbounded disk usage. Corruption or unknown schema is recoverable by rebuilding. An explicit refresh may report incomplete facts and must not publish them as complete. No timer, service, daemon or background process required.

## 6. CLI and standalone behavior

Preserve existing repository commands and comparison behavior. In a normal Git repository, current invocation remains valid. Inside a managed repo, default to repository execution scope even when surrounding topology is available. From an explicitly selected multi-repo root, an analysis may plan across the discovered inventory. Running multiple repositories requires explicit scope. Never infer execution permission solely from finding .graymoon.

Proposed commands and flags (confirm final syntax against existing System.CommandLine):

```bash
gm-impact analyze
gm-impact run
gm-impact run --format json --quiet
gm-impact dependencies refresh --path .
gm-impact analyze --scope workspace --path .
gm-impact run --scope workspace --path .
gm-impact analyze --scope feature --path .
gm-impact analyze --changed-package Example.Compression
gm-impact analyze --standalone
```

- Add a dependencies refresh subcommand to build/update Impact's static cache without test execution, restore, build, package publication or GrayMoon changes. A read-only inspect/status command can be considered only if useful. Explicit refresh is the mutating cache operation.
- Add --scope repository|workspace|feature, --standalone (disables surrounding context), and an explicit context/inventory input if required. Resolve feature scope from supplied authoritative membership or an explicit feature-root inventory; ordinary directory discovery cannot prove full intended feature membership. Missing explicit scope/inventory or malformed supplied context is an error, not a successful local downgrade.
- Preserve --base/--head semantics for repository scope. Multi-repo comparisons use explicit per-repo baselines; feature metadata may supply base commits. A global commit SHA must not be applied to unrelated repositories. Without baselines use a documented explicit comparison mode or report incomplete; do not silently treat a clean checkout as no feature changes.
- Keep analyze non-mutating by default: no restore, build, test, index or cache writes. It may refresh stale facts in memory. Run/dry-run can update the local cache and restore where already allowed by the existing command; document this clearly. Explicit dependencies refresh supports standalone cache preparation.
- Keep --all, --shadow, --dry-run, timeout, configuration, solution scoping, output formats and cancellation semantics. Validate conflicting options and scope restrictions. Remove --level class and provider-specific options. Doctor reports local prerequisites, scope, cache diagnostics and evaluated graph readiness, without installing or changing anything.
- Add repeatable --changed-package <id> for externally identified changed packages even when local Git diff is empty. Expected resolved versions, if supplied, use separate typed input. Do not treat an ID alone as proof that a candidate package has been published or restored.

## 7. Impact planning and package verification

Impact consumes the shared library's static graph to avoid redundant discovery, then obtains precision from existing Git/MSBuild/NuGet adapters. Do not replace evaluated local file ownership, test project classification, multi-target references or restore checks with XML guesses.

1. Resolve inventory and context; validate cached facts and current dependency-input fingerprints. Establish known versus unknown scope and live Git changes (correct base/HEAD plus working tree/index, as applicable). Explicitly validate available worktree paths and repository boundaries.
2. Refresh stale/incomplete static facts and consider potential incoming edges from consumers, not just changed producers. Evaluate uncertain structural inputs or conservatively expand the plan. Unknown edges, unavailable members or unsupported conditions must not lead to an unsafe no-impact result.
3. Map local changes to all owning projects using evaluated items and reverse ProjectReference closure. Include shared sources, test fixtures, custom build inputs and aggregate projects. Handle deletions with historical ownership evidence or broaden. Use no class filtering.
4. Detect candidate affected published packages through evaluated PackageId/IsPackable, pack targets, aggregate pack inputs and reverse project closure. Non-packable implementation assemblies bundled into a packable aggregate affect that package. PrivateAssets=All does not remove build/pack impact. Unknown custom pack targets broaden to candidate outputs. Candidate impact is not proof of byte-level package difference or permission to skip publishing.
5. Traverse affected producer packages to direct and resolved transitive consumers, then local project/test closure; incorporate explicit custom edges. Compute a fixed point and deduplicate. Detect cycles; reject invalid orchestration order. If version propagation or rebuilding a downstream package affects further consumers, include them. Distinguish potential propagation from verified actual resolved versions.
6. Report absent feature members and blocked downstream work. Before executing downstream tests, confirm intended upstream candidate versions are actually resolved for each relevant configuration/framework/RID and assets are fresh. Without verified packages, return blocked/incomplete, not a pass on old packages. GrayMoon or the user's own workflow publishes/propagates; Impact never performs those steps.
7. Revalidate plan inputs before execution and after runs where evidence could attach to changed content. Emit deterministic per-repository/project/package results, reason chains, availability, expected/actual package versions and completeness. Preserve partial execution evidence on failures.

The benefit for ordinary multi-repository users is independent discovery and test planning without GrayMoon. The benefit for GrayMoon users is identical dependency semantics, optional context precision and reuse of existing orchestration. The static graph does not make MSBuild, restore, actual package resolution or full verification unnecessary.

## 8. Semantic central package version analysis

Current ProjectSelector treats every .props change as full-suite. Keep that safety default except for a strictly recognised Directory.Packages.props version-only diff. Compare base and target contents with XML parsing, DTD prohibited. Start with unconditional literal PackageVersion Include and Version attributes (or an explicitly supported equivalent). Require unchanged non-version semantics and unique case-insensitive package identities; no unrelated edits, condition/property expressions, import changes, unknown metadata or package additions/removals. Formatting/comments alone may be ignored only after semantic equivalence is established. Unsupported diffs retain full-suite fallback.

Use evaluated PackageReference and fresh per-target project.assets.json dependency closures, including transitive changes due to version resolution. Compare old/new resolved closures when evidence is available; missing baseline closure or uncertain removals require expansion/full suite. Never infer consumers from the central package declaration alone. A package update affecting build targets/analyzers/content may affect projects even without runtime assembly references. Keep restore/evaluation configuration consistent. Tests must cover duplicate IDs, conditions, imported central files, direct/transitive references, no consumers, mixed structural edits and stale assets.

## 9. Remove CodeGraph from Impact

Remove --level and ClassLevel/SearchPath-specific analysis options, ClassAnalyzer, provider adapter and command discovery, ClassPlan, ClassFilter, bespoke CSharpFile parsing, class-specific reason codes and output. Remove provider doctor check, npm installation, CodeGraph sync/index cache steps and provider-only CI/tests. Inspect all references, including CliEnvironment, output document factory, report text, installed tool tests, GitAdapter ignore special cases and docs. Keep Git safety against generated local artefacts where independently necessary; never delete an existing user's .codegraph index. Keep ordinary test-result ClassName metadata for reporting and diagnostics, not filtering. Keep unrelated process-location utilities if needed. Update test runner signatures/callers, plan model, help, JSON schema/docs and all fixtures. Since initial release is not yet distributed, remove obsolete experimental fields cleanly; document changes and preserve compatibility for unrelated JSON consumers where possible. Retain historical evidence and decision records with a superseded notice, not active install guidance.

## 10. Correctness fixes from review - before release

| Priority | Existing area | Required correction and acceptance |
|---|---|---|
| P0 | ProjectSelector.FindOwners | Deleted sole linked source can disappear from evaluated items. Require historical ownership evidence, otherwise full-suite fallback for potentially linked deletion/rename. Test deleted last link, shared file and renamed/deleted project. |
| P0 | ImpactAnalyzer.AnalyzeAsync | After two unstable analyses, current code uses stale graph. Do not return successful selection with an obsolete inventory. Re-read under bounded stable-state attempt or fail explicitly; check newly created test projects and mutation before execution. |
| P0 | ProjectEvaluation.IsRestored / ProjectReader.RestoreAsync | Assets existence is not freshness. Validate restore inputs, SDK, configuration, frameworks and relevant properties. Restore when allowed, re-evaluate after restore; analyze remains non-mutating and conservative. Test changed central pins, conditional test references and stale assets. |
| P0 | ResultFile.Read / TestRunner.Evaluate | PassedButRunAborted and Warning must not imply completed pass; validate run summary, supported outcomes, counters, test completeness and unique expected target framework results. Missing/duplicate/damaged/aborted evidence is runner failure, even exit 0. Do not blindly ignore runner errors based on text prefix. Test partial TRX, aborted run, mismatched counters and missing/duplicate TFM. |
| P1 | ImpactPipeline | Shadow must run full suite even when comparison has no changes (preserve explicit CI base safety; document behaviour). No-change analysis needs a graph for shadow. Test empty diff and excluded failing project. |
| P1 | ShadowComparison | After class removal, membership alone decides whether a failed test was included; absent class name must not hide a missed project. Test missing class metadata in selected and excluded projects. |
| P1 | ProcessGate / ProcessRequest | Replace 256 Mi-character stdout default with operation-specific bounded capture. Drain all streams without unbounded allocations; structured output truncation/incomplete pipe is an explicit failure. Keep bounded diagnostic tail, optional verbose output, cancellation and process-tree termination. Stress-test concurrent large output and incomplete reads. |
| P1 | Selection evidence | Support explicit implicit dependencies (prefer normal MSBuild items; add a minimal declarative mechanism only where necessary). Unknown dependencies broaden selection; do not special-case a particular repository. |

Do not claim correctness from a successful process exit alone. Keep the VSTest-only policy for now; MTP is a separate feature and unsupported projects must fail explicitly rather than be skipped.

## 11. Performance and maintainability

Measure before optimising. Add invalidation-aware local project graph caching after correctness: cache evaluated data by canonical repo identity, SDK, configuration, framework, import/content fingerprints, inventory and restore state. Never share stale graph between worktrees. Keep snapshots and caches local, bounded and atomic; invalid cache is a miss, not an error that narrows the plan. Separate the Impact-owned static topology cache from the evaluated project cache. Share fingerprint primitives with GrayMoon.Dependencies, not storage or application-specific invalidation policies. Prefer simple async bounded concurrency; default test execution sequential, optional parallelism only after proving isolation and resource limits. Avoid duplicate restore/build where sound; don't bypass build for stale sources. Do not introduce source indexing, background daemons, new databases or AI dependencies.

## 12. Output and orchestration

Keep human output concise; JSON stdout remains machine-readable and progress goes to stderr. Add versioned multi-repository result contract including context/revision, scope, comparisons, reason chains, affected package candidates, expected/actual package versions, selected projects, missing/blocked repositories, analysisComplete, verificationComplete, timings, per-project outcomes and warnings. Distinguish successful analysis from completed verification; no affected tests is not the same as blocked work. Document exit codes and schema changes. Avoid leaking local paths or private metadata into public evidence.

A future GrayMoon MCP operation may call Impact to obtain a plan, add authorised missing repositories, prepare/publish/propagate through existing GrayMoon mechanisms and re-plan/run at each dependency level. No new MCP endpoint is necessary for this initial implementation. Preserve authorisation, CI gates and explicit destructive cleanup. Never automatically merge based on Impact's targeted result alone.



## 13. Implementation task DAG and sequencing

This is a proposed cross-repository follow-up, not an alteration to the completed tasks of the original graymoon-impact record. Prepare the formal specification, review and work-item approval before starting implementation. Keep commits scoped and preserve existing branch protections and CI. Release ordering matters: a new package must be available and verified before a consumer pins it.

| ID | Repository | Depends on | Deliverable and gate |
|---|---|---|---|---|
| D01 | Workspace | - | Review and approve this revised scope; decide delivery branches, new repository and package release policy |
| I01 | Impact | D01 | Remove CodeGraph end-to-end; retained test-result class metadata; build/test/pack, no Node dependency |
| I02 | Impact | I01 | Reproduce and correct deleted linked ownership, unstable inventory, restore freshness and TRX completeness |
| I03 | Impact | I02 | Shadow empty-diff/missing-class correctness, bounded process output, explicit implicit dependency support |
| L01 | Dependencies | D01 | New independent package solution, GitVersion and CI; BCL-only AOT-compatible API, characterization fixtures |
| L02 | Dependencies | L01 | Extract static project/central/packaging parsing; diagnostics, import and path safety, preserve legacy facts |
| L03 | Dependencies | L02 | Pure producer matching, graph traversal, levels, ambiguity/cycles, typed explicit edges |
| L04 | Dependencies | L03 | Declared ProjectReference, input fingerprints, inventory provenance and completeness tests; pack/install and approved package publication |
| G01 | GrayMoon | L04 | Worker and App consume pinned library; remove duplicated parsing/graph logic, preserve behavior and DB/context policy; AOT/CI parity |
| I04 | Impact | I03, L04 | Consume shared library; scope discovery, Impact-owned cache and explicit refresh, safe invalidation |
| I05 | Impact | I04 | Semantic central pin changes and actual NuGet consumer closure; affected publishable aggregate packages |
| I06 | Impact | I05 | Multi-repository planning and execution, optional context input, baselines, missing/blocked state, resolved candidate package checks |
| G02 | GrayMoon/Workspace | G01, I06 | Optional context handoff design/contract validation; no JSON exporter; add package repository to managed workspace only with approval |
| I07 | Impact | I06 | Evaluated graph cache and measured performance; compare full-suite shadow outcomes |
| V01 | All | G01, G02, I07 | Cross-platform verification, AOT, packaging, integration and documentation review |

I01-I03 and library work can proceed independently after approval. Do not block standalone Impact correctness fixes on extraction. Characterize existing GrayMoon behavior before changes; do not retain two production implementations of shared algorithms as a permanent fallback. Only the consumer owns cache persistence. Keep migration changes narrow and avoid altering unrelated UI, features or CodeGraph integration in GrayMoon.

## 14. Acceptance and verification

### Shared library

- Same declared package identities and relationships as existing GrayMoon for supported conventional projects; explicit diagnostics for differences/unknowns. Golden fixtures exercise central versions, nested props/targets, literal imports, conditions, duplicate producer IDs, physical/generated policy, local references, cycles, stable identities, custom edges and deterministic ordering.
- Handles .csproj/.fsproj/.vbproj without narrowing Impact's inventory. Malformed/inaccessible files, external imports, linked directories and path escapes do not silently create complete graphs.
- NuGet package builds, packs and installs; Native AOT/trimming smoke consumer publishes and runs on supported platforms. No GrayMoon application or runtime database dependency, no required SDK process for static XML parsing.

### GrayMoon

- Existing dependency levels, package updates, generated package behavior, ambiguous references, context-specific projections and read-only rules remain correct. Existing Worker rewrite and repository lease tests pass. Native AOT Worker build verified; App tests cover mapping from library graph to persistent rows. No new JSON export or cache lifecycle.
- Real workspace parity may be verified locally; never publish private repository names, contents or topology. No actual private workspace data in public fixtures.

### Impact

- Existing single-repository command behavior works without GrayMoon or Node. No active CodeGraph options, providers, caches, CI setup or provider tests. No deletion of user-owned .codegraph indexes.
- Fresh/missing/corrupt/incompatible/stale cache, changed inventory, unknown imports, concurrent refresh, symlink/path escape, ambiguous producer and new/deleted repository tests. Analyze remains non-mutating; explicit refresh writes only its local cache. Worktree caches isolated. No assumption that cached version equals actual restore.
- Synthetic multi-repo fixture includes an aggregate package bundling a non-packable implementation, direct/transitive consumers, clean downstream checkout, unrelated repository, custom edge, unavailable feature member and package version propagation. Test changed leaf, changed shared abstraction, central pin-only changes, mixed structural edits, unknown dependency conditions, stale assets and wrong upstream candidate version. Never report complete verification for unavailable/blocked work.
- Regression evidence for every item in section 10; fail on old implementation then pass after fix. Shadow comparison cannot prove completeness but must expose misses; require full verification before merge.
- Measure cold/warm static discovery, evaluated graph time, selection and execution wall time, memory and selected projects/test counts on representative isolated and broad changes. Report analysis overhead and actual test reduction; no invented savings. Compare baseline before extraction and new behavior. Do not claim that repository/project counts imply equivalent time savings.
- Windows, Linux, macOS build/test, install smoke, CLI plain/rich/JSON, cancellation, bounded output and version checks. Preserve full required CI and repository protections. Independent review before release.

## 15. Out of scope and future choices

No class-level analysis, Roslyn replacement, runtime coverage system, MTP support, standalone dependency CLI in the shared package, GrayMoon DB reads, dependency exporter, automatic publication, PR merge or automated feature creation. No new abstraction simply for anticipated future consumers. Consider optional evaluated dependency adapter in a separate library only if a second genuine consumer needs it. Revisit symbol-level selection only with compelling measured benefit and reliable fallback.

New design choices requiring review: exact shared library public API and package release policy; final cache DTO schema, scope/context CLI spelling, and whether GrayMoon supplies optional context input directly or through existing MCP orchestration. These are not existing features. This plan has no implementation authority.

## References

- GrayMoon.App/Repositories/WorkspaceProjectRepository.Merge.cs, WorkspaceProjectRepository.DependencyStats.cs, WorkspaceProjectRepository.GeneratedPackages.cs.
- GrayMoon.Worker/Services/CsProjFileParser.cs, CentralPackageVersions.cs, ProjectPackagingResolver.cs, CsProjFileService.cs.
- GrayMoon docs/architecture/03-data-model-and-persistence.md and 04-runtime-communication-and-concurrency.md.
- GrayMoon.Impact docs/evidence/selection.md, docs/evidence/roslyn-research.md, docs/architecture.md, docs/json-output.md, Core Analysis/ImpactAnalyzer.cs, Selection/ProjectSelector.cs, Projects/ProjectEvaluation.cs and ProjectReader.cs, Running/ResultFile.cs and TestRunner.cs, ImpactPipeline.cs, Processes/ProcessGate.cs, CLI options/application/output.
- Previous proposal: GrayMoon.Impact commit 1296f31b46711b2f768765224b7cfa1f2e8db128; prior work item: GrayMoon.Workspace docs/engineering/work-items/graymoon-impact/.
