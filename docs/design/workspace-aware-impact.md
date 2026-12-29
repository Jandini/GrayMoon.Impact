# Workspace-aware impact analysis — design and implementation plan

Status: proposed; documentation only. No implementation or migration is authorised by this document alone.

## 1. Decision and scope

GrayMoon.Impact becomes a deterministic .NET project/package-level verification engine. Remove experimental CodeGraph-based class selection from Impact rather than replacing it with another symbol index. GrayMoon's separate CodeGraph integration for exploration, visualisation and agent navigation is not affected. Existing research remains historical evidence, not an active feature.

GrayMoon exports a portable, versioned dependency snapshot at `.graymoon/dependencies.json` in the root of each workspace and feature. Impact consumes it optionally; it must remain useful as a standalone .NET tool without GrayMoon, SQLite, EF Core, a running service, Node.js, an MCP server or AI inference. Preserve the framework-dependent dotnet tool distribution, package ID GrayMoon.Impact, executable gm-impact, GitVersion, System.CommandLine, Spectre.Console and source-generated JSON. Do not introduce a shared runtime package or duplicate GrayMoon's persistence model. Do not change the existing shared graymoon.json workspace definition.

The snapshot supplies the cross-repository topology; Git supplies current changes; evaluated MSBuild and NuGet supply local project ownership, configuration-specific dependencies and actual resolved package identities; VSTest/TRX supplies execution evidence. GrayMoon owns workspace membership, worktree creation, package publication, version propagation, authorisation and integration. Impact never performs these operations. Targeted testing accelerates iteration; it is not a substitute for required complete CI and integration verification.

### Evidence and baseline

Reviewed GrayMoon.Impact branch graymoon-impact at e20618dec500bb80e390bca201e18ddb257ea611 and GrayMoon main at 53b40148844646645a0db422ffd3662d1695a697. GrayMoon's former engineering branch was unavailable. Reconfirm current code before implementation. Impact's evidence/selection.md records 30 class-level analyses, zero additional reductions, median analysis 42 s and worst 337 s; CodeGraph was queried only twice. evidence/roslyn-research.md records initial index 10–30 min and sync 142/419 s for 221/429 changed files on a busy machine. These are historical measurements, not universal performance guarantees. No new benchmark was run.

GrayMoon's WorkspaceProjects and ProjectDependencies store physical project/package identities and internal package relationships, not a complete evaluated MSBuild graph. Context-specific projections, generated packages, ambiguous references, repository custom dependencies, membership and branch baselines already exist. The export must use the authoritative context-scoped services and effective version rules, not reinterpret database rows independently.

## 2. Snapshot contract v1

A single JSON file per context, UTF-8, relative paths with forward slashes, deterministic ordering by stable identity, source-generated serialisation. Schema version is an integer; additive optional fields are allowed in v1; unknown major versions are rejected. Publish a JSON Schema, field semantics and synthetic golden fixtures under docs/contracts in both repositories (one canonical schema owned by GrayMoon, consumer fixture pinned and checked for compatibility). No external schema resolution at runtime.

Illustrative shape (hashes and IDs shortened for readability; production hashes must be full values):
```json
{
  "schemaVersion": 1,
  "producer": { "name": "GrayMoon", "version": "0.1.0" },
  "context": {
    "workspaceId": "workspace-1",
    "contextId": "feature-1",
    "kind": "feature",
    "name": "decoder-fix",
    "revision": 142
  },
  "generatedAtUtc": "2026-12-29T12:00:00Z",
  "topologyComplete": true,
  "repositories": [
    {
      "id": "repo-a",
      "name": "Example.Compression",
      "membership": "member",
      "checkoutPath": "Example.Compression",
      "state": "ready",
      "readOnly": false,
      "baseCommit": "...",
      "observedHead": "...",
      "effectiveVersion": "0.1.0-feature.1",
      "dependencyInputs": {
        "algorithm": "sha256-v1",
        "digest": "...",
        "complete": true
      }
    },
    {
      "id": "repo-b",
      "name": "Example.Documents",
      "membership": "not-in-feature",
      "checkoutPath": null,
      "state": "unavailable",
      "readOnly": false,
      "baseCommit": null,
      "observedHead": null,
      "effectiveVersion": null,
      "dependencyInputs": null
    }
  ],
  "projects": [
    {
      "id": "project-a",
      "repositoryId": "repo-a",
      "path": "src/Example.Compression/Example.Compression.csproj",
      "packageId": "Example.Compression",
      "kind": "package",
      "generated": false,
      "provenance": "context"
    },
    {
      "id": "project-b",
      "repositoryId": "repo-b",
      "path": "src/Example.Documents/Example.Documents.csproj",
      "packageId": "Example.Documents",
      "kind": "package",
      "generated": false,
      "provenance": "workspace"
    }
  ],
  "packageDependencies": [
    {
      "consumerProjectId": "project-b",
      "producerProjectId": "project-a",
      "packageId": "Example.Compression",
      "declaredVersion": "0.1.0-main.18",
      "provenance": "workspace"
    }
  ],
  "customRepositoryDependencies": [],
  "ambiguousPackageReferences": [],
  "diagnostics": []
}
```

Normative semantics:
- Repository identity is the stable workspace-repository identity, not a directory name. Project identities are opaque within a snapshot; cross-snapshot comparison must use repository identity plus canonical project path or generated package identity, not ephemeral database row IDs. Consumer-to-producer direction is explicit; impact traversal reverses edges.
- A feature export contains all known workspace repositories, including absent members. For active members use context-specific projects and consumer edges; for absent members use workspace observations explicitly labelled as such. Never borrow the workspace's HEAD, version, checkout or readiness as a feature member's. Remap edges using stable project/package identities. Include generated packages and their owning repositories when known. If identity is ambiguous, preserve all candidate producers and the consumer as unresolved metadata rather than choosing one. Include custom dependencies even when no package edge exists.
- A workspace-root export represents the special workspace context, not the currently selected feature. A feature's checkoutPath must resolve relative to its own root. Null means unavailable; never silently execute against the base workspace. A workspace-role repository may use ".". If actual worktrees are inaccessible or outside the supported context root, mark them unavailable and explain why. Paths to projects are relative to their owning checkout.
- Declared version is not proof of installed package version. Effective repository version is a planning hint, not proof that a package is published or consumed. Represent unknown values explicitly. No credentials, tokens, remote URLs containing secrets, user environment, absolute home paths, or raw DB entities.
- topologyComplete means the producer has a complete known inventory and projection for the stated scope, not that static analysis is semantically exhaustive. Pending scans, unresolved identities or unknown dependencies must carry diagnostics and prevent unsafe exclusions. No arbitrary commands in JSON. No transitive closure stored.

## 3. GrayMoon producer

Read the current main architecture and use existing context resolvers, projection coordination and repository readiness/version services. Relevant areas: AppDbContext.Features.cs, WorkspaceProjectRepository, WorkspaceRepositoryStateWriter, FeatureFinalizationCoordinator, WorkspaceStateRecomputeScope and worker path/file operations. Exact placement is an implementation decision following review, not a mandate to add a new service layer for each concern.

Create a small snapshot projection/serializer and a context-scoped publishing coordinator. Where the App and Worker are separated, use the Worker owning the actual checkout to write the file; do not assume App paths are on the same machine. Resolve root and context explicitly. Produce consistent rows using a short read snapshot and existing projection coordination. Close database transaction before filesystem or remote worker IO. Serialize only after collecting complete input; don't export inconsistent half-synced data as ready.

Publish after workspace synchronisation, completed feature preparation, membership changes (including dynamic addition/removal), project/edge/custom dependency changes, effective version changes and any context state change affecting exported fields. Coalesce duplicate requests per context; serialize writes and suppress older generations overwriting newer ones. Avoid regeneration for UI navigation, ordinary source edits with unchanged exported inputs, or timers. Ensure a change in workspace topology also invalidates dependent feature exports. Do not assume StateRevision alone tracks every project edge/custom dependency change: explicitly cover all projection writers or maintain a dedicated topology generation. Use a monotonic generation for ordering, and content equality for no-op suppression. Recover after process restart or failed writes during the next authoritative sync; surface export status without presenting old content as fresh.

Write a same-directory temporary file, flush/close, replace atomically using the platform-appropriate API, and remove abandoned temporary files. Readers see complete old or complete new data. Do not delete a valid snapshot before replacing it. Handle removal of a context and failed exports explicitly. A failed replacement cannot guarantee invalidation of the old file; consumers must independently validate and fail closed. Use local ignore configuration for generated files when the root is in Git; never commit runtime snapshots or overwrite user-authored ignore rules. Do not change shared workspace manifests.

Fingerprint specification must be common to both tools: deterministic UTF-8 canonical path inventory, length-delimited fields and SHA-256 content hashes for project files, relevant .props/.targets, Directory.Packages.props, NuGet config, global.json, solutions and dependency-affecting imports, including additions/removals and configuration-dependent inputs. Include SDK/evaluation context where appropriate. If external imports, ignored inputs, generated inputs or unresolved conditions cannot be enumerated, mark incomplete; do not claim that timestamps or HEAD alone establish correctness. Keep a fast path for ordinary source edits but never use the fingerprint as proof of changed-file ownership or actual restore freshness.

## 4. Impact consumer and execution model

Keep the existing CLI/Core projects. Add cohesive Workspace/ or Dependencies/ components within Core (discovery, DTOs, validation, graph traversal, planning). Avoid a third runtime assembly until justified. Use System.Text.Json source generation. Keep project selection a pure deterministic operation; process/filesystem access belongs in adapters. Bound file size/depth/counts, reject duplicate IDs, invalid enums, dangling edges, cycles that cannot be handled, path traversal, ambiguous context and unsafe symlink escapes. Canonicalise actual paths and ensure authorised checkout containment. Treat JSON as untrusted planning data, not an authorisation mechanism.

CLI proposal:
- gm-impact analyze/run inside an ordinary Git repository: current repository behaviour.
- Inside a managed repository, retain repository scope by default (use snapshot for relevant context); from workspace/feature root, analyze may discover the matching context and plan across it. Workspace-wide execution requires explicit scope, e.g. gm-impact run --scope feature. Never widen execution silently.
- Add --scope repository|feature|workspace, --dependencies <path> and --standalone. Reject conflicting flags, scope-mismatched snapshots and ambiguous discovery; nearest valid enclosing context must actually contain the checkout. Explicitly supplied invalid/missing data is an error. If no snapshot exists, ordinary repository usage still works; an explicitly requested multi-repository scope cannot silently degrade to a local success.
- Add repeatable --changed-package <id> for standalone or externally supplied impact. Optionally accept expected resolved versions via a separate structured input if needed; do not conflate ID and version. Keep existing --base/--head semantics for repository scope; feature scope defaults to per-repository recorded base, plus working tree/index changes. Require explicit per-repository comparison when baselines are missing; a global SHA must not be applied across unrelated repositories. Preserve --all, --shadow, --dry-run and output format semantics. Doctor reports snapshot discovery, version, validation, scope and readiness; no provider checks.
- Analyze is non-mutating (no restore/build/test, no index writes). Run can perform normal restore/build of selected available projects, subject to user-selected scope. No publishing, Git modification, dependency pin changes or feature membership changes. Plan blocked downstream work explicitly when correct upstream packages are not available.

Planning algorithm:
1. Discover context and validate snapshot, membership and input fingerprints. Determine local Git changes from correct base/HEAD plus index and working tree. Do not substitute cached GrayMoon change entries for live Git.
2. Re-evaluate changed/incomplete structural inputs with current MSBuild where possible. Invalidate or expand stale topology, including potential incoming edges from consumers, not just the changed producer. If scope completeness cannot be established, return an incomplete plan/nonzero result; never assert all required tests passed.
3. Use file ownership and reverse ProjectReference closure for local impacted projects/test projects. Include all owners of shared inputs. Treat unknowns conservatively.
4. Determine affected package producers using evaluated package identity/IsPackable, aggregate pack inputs and project closure. A non-packable implementation bundled into a packable aggregate affects that package. PrivateAssets alone does not remove build/pack impact. Unknown custom pack targets broaden to all candidate outputs of the repository. Report affected candidates, not a claim of binary difference or permission to skip publishing.
5. Propagate package impact through direct and resolved transitive NuGet consumers and custom repository edges, then local reverse project edges. Iterate to fixed point; deduplicate cycles and report invalid orchestration cycles. Keep absent members in the potential impact set. Do not execute absent checkouts or substitute a different context.
6. Before downstream execution, confirm required packages resolve to the intended versions and fresh assets for each selected configuration/framework/RID. If upstream publication or pin update is pending, report blocked rather than test old versions and mark success. GrayMoon performs preparation; re-plan after it completes.
7. Produce ordered deterministic repository/project/package results with reason chains, available/missing/blocked state and completeness. Revalidate before execution and after runs where evidence could otherwise be attached to changed content. Preserve per-project results on failure.

## 5. Semantic central package version analysis

Current ProjectSelector treats every .props change as full-suite. Keep that safety default except for a strictly recognised Directory.Packages.props version-only diff. Compare base and target contents with XML parsing, DTD prohibited. Start with unconditional literal PackageVersion Include and Version attributes (or an explicitly supported equivalent). Require unchanged non-version semantics and unique case-insensitive package identities; no unrelated edits, condition/property expressions, import changes, unknown metadata or package additions/removals. Formatting/comments alone may be ignored only after semantic equivalence is established. Unsupported diffs retain full-suite fallback.

Use evaluated PackageReference and fresh per-target project.assets.json dependency closures, including transitive changes due to version resolution. Compare old/new resolved closures when evidence is available; missing baseline closure or uncertain removals require expansion/full suite. Never infer consumers from the central package declaration alone. A package update affecting build targets/analyzers/content may affect projects even without runtime assembly references. Keep restore/evaluation configuration consistent. Tests must cover duplicate IDs, conditions, imported central files, direct/transitive references, no consumers, mixed structural edits and stale assets.

## 6. Remove CodeGraph from Impact

Remove --level and ClassLevel/SearchPath-specific analysis options, ClassAnalyzer, provider adapter and command discovery, ClassPlan, ClassFilter, bespoke CSharpFile parsing, class-specific reason codes and output. Remove provider doctor check, npm installation, CodeGraph sync/index cache steps and provider-only CI/tests. Inspect all references, including CliEnvironment, output document factory, report text, installed tool tests, GitAdapter ignore special cases and docs. Keep Git safety against generated local artefacts where independently necessary; never delete an existing user's .codegraph index. Keep ordinary test-result ClassName metadata for reporting and diagnostics, not filtering. Keep unrelated process-location utilities if needed. Update test runner signatures/callers, plan model, help, JSON schema/docs and all fixtures. Since initial release is not yet distributed, remove obsolete experimental fields cleanly; document changes and preserve compatibility for unrelated JSON consumers where possible. Retain historical evidence and decision records with a superseded notice, not active install guidance.

## 7. Correctness fixes from review — before release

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

## 8. Performance and maintainability

Measure before optimising. Add invalidation-aware local project graph caching after correctness: cache evaluated data by canonical repo identity, SDK, configuration, framework, import/content fingerprints, inventory and restore state. Never share stale graph between worktrees. Keep snapshots and caches local, bounded and atomic; invalid cache is a miss, not an error that narrows the plan. Separate repository topology reuse from evaluated project cache. Prefer simple async bounded concurrency; default test execution sequential, optional parallelism only after proving isolation and resource limits. Avoid duplicate restore/build where sound; don't bypass build for stale sources. Do not introduce source indexing, background daemons, new databases or AI dependencies.

## 9. Output and orchestration

Keep human output concise; JSON stdout remains machine-readable and progress goes to stderr. Add versioned multi-repository result contract including context/revision, scope, comparisons, reason chains, affected package candidates, expected/actual package versions, selected projects, missing/blocked repositories, analysisComplete, verificationComplete, timings, per-project outcomes and warnings. Distinguish successful analysis from completed verification; no affected tests is not the same as blocked work. Document exit codes and schema changes. Avoid leaking local paths or private metadata into public evidence.

A future GrayMoon MCP operation may call Impact to obtain a plan, add authorised missing repositories, prepare/publish/propagate through existing GrayMoon mechanisms and re-plan/run at each dependency level. No new MCP endpoint is necessary for this initial implementation. Preserve authorisation, CI gates and explicit destructive cleanup. Never automatically merge based on Impact's targeted result alone.

## 10. Implementation order and release gates

1. Remove CodeGraph end-to-end; simplify selection/reporting and update tests/docs. Land correctness fixes in section 7 with focused regression tests. Establish green standalone baseline.
2. Define and review JSON Schema v1 and synthetic fixtures; implement GrayMoon exporter with context isolation, atomic publication, missing-member topology, ambiguity and concurrency tests.
3. Implement Impact reader/discovery/validation and repository-level reuse, then cross-repository planning and explicit execution scope. Test no snapshot, corrupt/unknown schema, stale snapshot, invalid path, wrong context, two concurrent features, missing membership, custom edges, generated package and cycle.
4. Implement semantic central package changes and package-aware closure, aggregate producer detection, resolved-version verification and blocked state. Synthetic multi-repo fixture must include an aggregate package with bundled non-packable implementation, direct/transitive consumers, a clean consumer, an unrelated repository and an absent feature member.
5. Add cache and benchmark representative changes: isolated leaf, shared abstraction, central pin-only update, aggregate package, missing feature member and full fallback. Measure cold/warm analysis, total wall time, memory, selected tests, builds and runner minutes. Compare shadow full suite outcomes and investigate every miss; no invented savings or automatic threshold-based safety claims.
6. Run build/test/pack/install smoke tests on Windows, Linux and macOS; validate plain/rich/JSON output and cancellation; verify no Node/CodeGraph prerequisite remains. GrayMoon integration tests must cover worker-local paths, update races, no DB schema dependency in Impact, no generated snapshot committed, no secret fields and failed export. Exercise real private workspaces locally, without publishing their names, topology or data in public repositories. Keep required full verification before merge.

Definition of done: independently useful CLI; portable stable snapshot; correct context-specific dependency planning; no false successful verification when inputs are stale, packages unresolved or worktrees absent; regression fixes covered; documented fallback semantics; green supported-platform CI. Do not modify source code until implementation is separately requested.

## References

- GrayMoon: docs/architecture/03-data-model-and-persistence.md, docs/architecture/04-runtime-communication-and-concurrency.md, src/GrayMoon.App/Data/AppDbContext.cs and AppDbContext.Features.cs.
- Impact: docs/evidence/selection.md, docs/evidence/roslyn-research.md, docs/architecture.md, docs/json-output.md, Core Analysis/ImpactAnalyzer.cs, Selection/ProjectSelector.cs, Projects/ProjectEvaluation.cs and ProjectReader.cs, Running/ResultFile.cs and TestRunner.cs, ImpactPipeline.cs, Processes/ProcessGate.cs, CLI options/application/output.
