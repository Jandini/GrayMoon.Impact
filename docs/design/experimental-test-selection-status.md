# Executable POC: experimental test selection

The initial slice is available via:

```powershell
pwsh ./dev/Install.ps1
# In the repository being tested:
gm-impact run --experimental-test-selection
gm-impact run --experimental-test-selection --base HEAD~1
gm-impact run --experimental-test-selection --shadow --base HEAD~1 --format json
```

Only the explicit switch enables the new selector. Existing commands retain their project-level behavior; `--all` bypasses it. Shadow runs the full suite and compares failing methods against the provisional plan. No GrayMoon-specific names, traits or exclusions are used.

The selector builds a detached baseline and the current project closure, resolves actual MSBuild TargetPath values, verifies project output copies, hashes symbolic IL bodies and compares both dependency graphs. It reconciles xUnit method identities with VSTest discovery, generates filters, then checks TRX method counts. Dynamic reflection, file reads, process execution and several DI/serialization boundaries widen the plan. Mono.Cecil is the sole additional analysis dependency. The design borrows the approach of [TestTrace](https://github.com/matt-storey/testtrace/tree/a85bf64f7ba05226f9d0e07137c9b57c514b8592) and conservative widening/shadow validation from [dotnet-tia](https://github.com/SebHenn/dotnet-tia/tree/45144ef92347075cfabdcbd436396bf31f3c2e5d).

## Limitations of this slice

- Single-target xUnit/VSTest, existing C# files and supported text resources with comparable builds only. Structural changes, added/deleted files, unsupported resources, ambiguous identities, changed output dependencies, no useful selection or oversized filters retain whole-project execution. Modified JavaScript/CSS/JSON/HTML/text resources can seed generic resource-reading methods and reverse callers even without IL changes, provided the output graph remains comparable. This does not prove path-specific independence; changed copied outputs and unsupported cases still widen to the whole project.
- Known dynamic boundaries widen by reachability; arbitrary reflection, external callbacks, cross-project source reads, shared global state and unknown runtime behavior remain unproven. The existing project scope can itself miss cross-project file reads. Do not rely on this as a merge gate.
- Discovery is currently conservative console reconciliation rather than a structured discovery protocol. Theory rows are checked by method and count, not exact case ID.
- The baseline is rebuilt in an isolated detached worktree for each invocation; its path is stable under an exclusive local lease when possible (to preserve deterministic graph cache keys), and its contents are removed after use; builds in that fresh checkout use normal incremental MSBuild behavior so shared references can be reused within the invocation. Graph snapshots are cached by exact output bytes and analysis scope, with bounded, atomic, local persistence. Skipping the baseline build entirely requires additional input provenance. Exact resource path analysis and the full validation matrix are outstanding. No performance or correctness claim for GrayMoon has been established.
- Native AOT compatibility and package footprint must be verified after the additional dependency.

Use the full suite before merge. See [automatic-test-selection.md](automatic-test-selection.md) for the complete design and acceptance gates.
