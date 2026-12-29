# Evidence: the selection on real commits of GrayMoon

Date: 2026-12-29. The repository has 9 projects, three of them with tests. All runs are on one Windows computer that did other work at the same time, so the times are too high and only their ratio is useful.

**Result.** The project level left out no failing test that its rules can see. It selects a median of 76% of the tests. The class level never selected less than the project level here.

## How much is selected

The plans of the last 60 commits, each compared with its parent:

| Plan | Commits |
|---|---|
| `App.Tests` only | 33 |
| `App.Tests` and `Worker.Tests` | 9 |
| All three test projects | 15 |
| `Worker.Tests` only | 2 |
| No test project | 1 |

- By number of tests: median 76.1%, mean 81.5%.
- By time on the development computer, where `App.Tests` took 101 s, `Common.Tests` 21 s and `Worker.Tests` 389 s in one full run: a plan with `App.Tests` only is about 20% of the full suite, and the mean is about 53%. This is a calculation from one run.
- In GitHub Actions `App.Tests` is the slow project and all three run at the same time. There a plan with `App.Tests` saves almost no waiting time. See [roslyn-research.md](roslyn-research.md).

## Missed tests

A shadow run makes the plan, runs the full suite, and compares. A commit of `main` has no failing tests, so the runs use the new tests of a commit with the old product code. In 10 runs only the code of `GrayMoon.Worker` is old: the rows with a plan of `Worker` only, and `2c72accc`.

22 commits. The column "Failed tests" has the failed and all tests of each project. The times are the sum of the `dotnet test` runs with their builds. They are given only when all three projects were built, because a failed build ends early.

| Commit | Plan | Failed tests | Missed | Time of the plan and of the full suite |
|---|---|---|---|---|
| `0153903e` | Worker | App 0 of 5289; Common 0 of 480; Worker not built | 0 | - |
| `2c72accc` | App, Worker | App 0 of 11273; Common 0 of 555; Worker not built | 0 | - |
| `2cf69a39` | App, Common, Worker | App not built; Common not built; Worker 1 of 1269 | 0 | - |
| `333423da` | App | App 1 of 6138; Common 0 of 484; Worker 0 of 1331 | 0 | 102 of 513 s (20%) |
| `40d10d3a` | Worker | App 0 of 5485; Common 0 of 480; Worker not built | 0 | - |
| `4a91dceb` | App | App 2 of 6258; Common 0 of 487; Worker 0 of 1331 | 0 | 251 of 1689 s (15%) |
| `51270c60` | App | App 1 of 5979; Common 0 of 484; Worker 0 of 1270 | 0 | 329 of 966 s (34%) |
| `6360d6de` | App | App 3 of 6218; Common 0 of 484; Worker 0 of 1331 | 0 | 124 of 619 s (20%) |
| `71b47a16` | Worker | App 0 of 5924; Common 0 of 484; Worker not built | 0 | - |
| `843bcc13` | Worker | App 0 of 5774; Common 0 of 480; Worker not built | 0 | - |
| `85d3eaf7` | Worker | App 0 of 5294; Common 0 of 480; Worker not built | 0 | - |
| `a432bb6c` | Worker | App 0 of 5511; Common 0 of 480; Worker not built | 0 | - |
| `b2edb4ca` | App, Common, Worker | App not built; Common 0 of 484; Worker 2 of 1331 | 0 | - |
| `ba45fa0e` | App | App not built; Common 0 of 484; Worker 0 of 1331 | 0 | - |
| `c4d882fb` | App | App not built; Common 0 of 484; Worker 0 of 1331 | 0 | - |
| `daaf035e` | App | App not built; Common 0 of 484; Worker 1 of 1270 | 1 (not real) | - |
| `e5204ad5` | Worker | App 0 of 5498; Common 0 of 480; Worker 4 of 1173 | 0 | 1071 of 1456 s (74%) |
| `e58e4046` | Worker | App 0 of 6266; Common 0 of 487; Worker 4 of 1338 | 0 | 660 of 877 s (75%) |
| `e5bb6ec5` | App | App not built; Common 0 of 480; Worker 0 of 1269 | 0 | - |
| `ef848408` | App | App not built; Common 0 of 487; Worker 0 of 1331 | 0 | - |
| `f2e4d787` | Worker | App 0 of 6001; Common 0 of 484; Worker not built | 0 | - |
| `ff9a3be3` | App, Common, Worker | App not built; Common not built; Worker 0 of 1331 | 0 | - |

- **All three projects were built in 6 of 22 runs.** In the others the new tests of at least one project need new code and do not compile. Such a run shows only that the other projects have no failing test outside the plan.
- 18 failing tests were in projects of the plan.
- **`daaf035e` is not a missed test.** `AiCliRunnerTests.Huge_output_is_capped_and_rejected` reached its limit of 60 seconds. The commit changes no file of `GrayMoon.Worker`, `GrayMoon.Common` or `GrayMoon.Abstractions`, the only projects that `Worker.Tests` refers to. On the unchanged commit the class passed five times out of five. The same test failed in two other runs.
- Some of the failures in `Worker.Tests` can also come from the load of the computer. They were not examined one by one, because they are in the plan.

## A known gap

`BranchActivitySource.cs` in `GrayMoon.App.Tests` reads source files of `GrayMoon.Worker`, and the project does not declare this. A change of `GrayMoon.Worker` alone then does not select `App.Tests`. The shadow runs did not show it, because no change broke that test.

With a `None Include` of these files in the test project, as the README describes, the plan has both projects. This was checked on a copy of the repository.

## The class level

Plans with `--level class` for 30 commits:

| Reason why a project stays whole | Projects |
|---|---|
| `not-csharp` | 12 |
| `partial-type` | 10 |
| `too-many-files` | 3 |
| `support-file-affected` | 2 |
| `support-file-changed` | 1 |
| `file-deleted` | 1 |

Six more commits need the full suite. **No commit got a plan with classes.** So its plans are those of the project level, and it leaves out the same tests. The analysis took 13 to 337 s, median 42 s. CodeGraph was asked in 2 of the 30; the other plans stop before that.

## Not checked

- Other repositories.
- A complete shadow run for each commit, because old code and new tests often do not compile together.
