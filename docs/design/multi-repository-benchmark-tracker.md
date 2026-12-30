# Multi-repository benchmark tracker

**Public POC tracker — anonymous cohort identifiers only.** Named repository inventory, exact source scenarios and raw evidence are maintained separately in a private companion. IDs are opaque; do not publish the mapping, repository identifiers, private commit hashes, test names, fixture details or raw logs here.

GrayMoon v9 is the current benchmark gate. Cross-platform regression tests and package validation passed; real recording completed and indexed execution passed (82.96 s, 1,190 rows). The full control failed one test; formal speedup validation is pending. All previously inaccessible cohorts are now readable. External benchmark execution remains deferred; no external benchmark timings have been measured yet.

## Repository progress

Inventory is preliminary, not complete test-project or code review. For each eligible cohort, complete full code/test-project inspection and environment readiness before baseline discovery. No scenario is marked passed until actual execution evidence exists.

| Cohort | Initial review | Readiness | Full baseline | Record | B/T/W | R/S/M | Timing review | Final |
|---|---|---|---|---|---|---|---|---|
| C01 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C02 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C03 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C04 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C05 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C06 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C07 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C08 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C09 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C10 | No test source identified; verify discovery | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C11 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C12 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C13 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C14 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C15 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C16 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C17 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C18 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C19 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C20 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C21 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C22 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C23 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C24 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C25 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C26 | Executable smoke adapter required | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C27 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C28 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C29 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C30 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C31 | Inventory + representative code/test review | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C32 | Workspace orchestration; separate scope | Pending | Pending | Pending | Pending | Pending | Pending | Pending |
| C33 | Archived; explicit opt-in only | Pending | Pending | Pending | Pending | Pending | Pending | Pending |

## Execution ledger

Create a distinct record for each cohort, eligible profile and scenario (B best, T typical, W worst, R resource, S structural, M mutation). Store detailed private evidence outside the public repository. Populate public metrics only when sanitized and approved.

| Cohort | Profile | Scenario | Baseline status | Record s / bytes / RSS | Analysis ms | Coarse wall s / rows | Indexed wall s / rows | Full wall s / rows | Missing/extra/skipped | Saved % / speedup | Status |
|---|---|---|---|---|---|---|---|---|---|---|---|
| — | — | — | Pending | — | — | — | — | — | — | — | Not run |

## Gates

- [x] Reusable measurement plan and preliminary anonymous inventory.
- [ ] Current GrayMoon benchmark completed and reviewed.
- [ ] Private execution environment, profile support and access verified.
- [ ] Full baseline and all scenarios per eligible cohort.
- [ ] Confirm failure detection and actual execution identities.
- [ ] Compare elapsed savings and identify regressions and incompatibilities.
- [ ] Differential recording performance included in a subsequent benchmark phase.

Use the [benchmark protocol](multi-repository-benchmark-plan.md). Do not mark no-test, unsupported, archived, or access-blocked cohorts as completed selective test successes.
