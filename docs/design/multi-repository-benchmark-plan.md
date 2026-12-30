# Multi-repository Impact benchmark plan

**Status:** accepted for analysis and proposed for execution; no new benchmark outcomes claimed. This is a public, reusable protocol. Private repository identities, source paths, fixtures, package credentials and raw logs must stay outside this repository.

## Objective

Establish whether recorded dependency selection saves actual elapsed developer time, preserves regression detection, and scales across different repository and test architectures. Compare full-suite, ordinary project-level Impact, and recorded method-level Impact independently. Do not equate a lower test count with faster execution or a green equivalent-change control with sound selection.

## Entry gate

Complete the current GrayMoon source-ownership benchmark first. Compare against a pinned equivalent baseline. If improvement is negligible, inconsistent or below the agreed objective, broaden the investigation. As a proposed operational threshold, less than 10% median elapsed improvement on comparable runs is not meaningful unless other correctness or scalability benefits justify it. Inventory and code analysis can proceed before the gate. External workloads must run in an approved private or local environment; public workflow logs and artifacts must not reveal private workload details.

## Repository inventory and readiness

For each repository independently:

1. Pin main commit, complete dependency lock, SDK, OS, architecture, adapter version, runner resources, fixture checksums and seeds. Inspect every project, test discovery, CI settings and external prerequisites. Record actual test method and row counts, not source file counts.
2. Distinguish xUnit/VSTest, other adapters, executable smoke tests, NativeAOT, fuzz, performance, corpus and platform/environment-dependent tests. Mark unsupported adapters explicitly. A library with no tests is not a zero-duration selection success.
3. Define equivalent eligibility profiles for normal CI, safe complete offline tests and optional environment-specific tests. Existing category filters, skips, runsettings, seeds and timeouts are part of the profile. Profile-aware index recording and execution must be implemented/validated where current complete-suite recording cannot safely satisfy the profile. Never silently omit tests.
4. Use standalone clones with pinned dependency packages first. Treat source-composed cross-repository validation as a separate workload, not a substitute for standalone results.
5. Use isolated temporary checkouts, read-only credentials, approved synthetic or sanitized fixtures, and no package publishing or repository pushes. Exclude real devices/production services unless separately approved and safely isolated. Restore source changes and verify checkout state after each case.

## Scenario matrix (per repository and eligible profile)

| ID | Scenario | Required behavior |
|---|---|---|
| B | Best case: narrow leaf body edit | Select demonstrated direct consumers, exclude independently tested features |
| T | Typical feature or local class edit | Execute actual dependent tests, including applicable fixtures |
| W | Worst case: common helper, interface implementation or shared infrastructure | Expand conservatively, up to the whole eligible suite |
| R | Resource or fixture edit | Include real resource readers and applicable opaque consumers; retain safe fallback |
| S | Structural/configuration/dependency edit | Detect invalid evidence; widen or fall back rather than use stale index |
| M | Controlled mutation with known regression oracle | Every failure found by the full control must also be found by selected execution |

Choose actual source-backed changes after inspecting implementation and dependent assertions. Use a behavior-preserving body change for timing and a separate temporary, intentional regression for mutation tests. Test both a changed test file and newly added/deleted test identities. Include historic regressions when safe. Test resource and structural scenarios where relevant; mark not applicable with a reason. Do not introduce production regressions, publish changed packages, or rely on arbitrary test exclusions.

## Measurement and controls

- Establish a passing full baseline. If baseline fails, report blocker and stop speedup claims for that profile. Record clean cold restore/build separately from realistic warm developer runs.
- Record the baseline index once and retain immutable evidence for each scenario. Capture build, preparation/weave, instrumented execution, reconciliation, storage, peak RSS, managed/resource uncertainty, recorded ownership and test identities.
- On identical modified source, measure ordinary full execution, coarse project-level execution, and indexed analyze plus actual indexed execution. Equalize warm/cold outputs, alternate order where practical and repeat warm comparisons at least three times. Report median/range and exact runner. Include selection, restore, build, discovery, execution and verification in wall time. Separate summed per-test durations from wall time.
- Preserve actual runner result identities and compare against the requested filter and full control. Count distinct methods and theory rows separately. Record extra/missing rows, skips, fail-open reasons and incorrect exclusions. Profile the most expensive selected classes and distinguish direct/state-machine/type/module/resource attribution from uncertainty-only additions.
- Compute saved time = full minus indexed; reduction percent = 100 × (1 − indexed/full); speedup = full/indexed; recording break-even = ceil(initial recording time / positive saved time). Also compare indexed versus coarse project-level selection. Never report a ratio from mismatched profiles or failed/incomplete executions. Include synchronous differential recording cost in net developer-cycle time when implemented.
- Re-run pinned scenarios after any selector/recorder fix. Run full suite before merging; historical evidence is provisional.

## Acceptance and exit criteria

No missed known failing test; actual execution reconciles with selected identities and eligible baseline; unexpected skips, extras and fallback reasons explicitly reviewed; no unsupported configuration labeled a successful selection. Analysis lookup target under 200 ms on comparable runners. Sub-minute selected execution and positive median net savings are workload-dependent objectives, not blanket guarantees. Worst cases may approach full-suite duration and small suites may be dominated by startup/build overhead. Report all such results honestly.

After precision and compatibility, implement and test synchronous differential recording: successive source changes, addition/removal of tests, fixture/DI changes, cancellation, branch/rebase races, immutable capture, atomic publication and no duplicate test execution. Compare net elapsed time including index synchronization. A private workload may be blocked pending permission or fixtures; never bypass access or publish it to obtain a result.

Use [the tracker](multi-repository-benchmark-tracker.md) to manage progress.
