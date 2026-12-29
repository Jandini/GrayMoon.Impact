# Research: an analysis of the C# code with Roslyn

Date: 2026-12-29. Question: is it worth it to find the affected test classes with Roslyn, in place of whole test projects or CodeGraph?

**Answer: not now.** The time that remains after the project level is mostly not C# time, a tool that does this exists already, and a cheaper change gives more. No work item was made. The section "When to look again" says what would change the answer.

Labels: **measured** (here), **read** (on the page or in the source of the other project), **derived** (calculated from measured values), **assumed**.

## Where the test time goes in GitHub Actions

Six successful runs of the workflow `Test` of GrayMoon, all of 2026-12-28, `ubuntu-latest`. The build takes 88 to 108 s and is separate from the tests (measured).

| Test project | Wall time | Note |
|---|---|---|
| `GrayMoon.App.Tests` | 410 to 524 s | About 11,270 tests |
| `GrayMoon.Worker.Tests` | 140 to 163 s | 98 s of the test time is one class, `LiveChangeArrivalTests` |
| `GrayMoon.Common.Tests` | 14 to 18 s | |

The three projects run at the same time, so the step takes as long as the App tests (measured).

The sum of the test times in `GrayMoon.App.Tests`, four runs (measured):

| Tests | Classes | Sum of the test times | Share |
|---|---|---|---|
| `...ScriptTests`, which test JavaScript | 31 or 32 | 1,007 to 1,228 s | 72 to 76% |
| All others | about 499 | 378 to 401 s | 24 to 28% |

About 3.2 to 3.6 tests run at the same time, so the others need about 110 to 120 s of wall time (derived).

Two conclusions:

- An analysis of C# cannot select the script tests. They read `.js` files, so it has to run them each time or needs a rule for them.
- What it can make smaller is about 115 s of App tests and 150 s of Worker tests. The limit set before the measurement was 180 s of execution in one project.

On the development computer the Worker tests are the slow part (390 s against 101 s for the App tests of an older commit). The operating system and the load make the difference, so local times say little about CI.

## The projects that do this already

| Project | License | What it does | Result (read) |
|---|---|---|---|
| [dotnet-tia](https://github.com/SebHenn/dotnet-tia) 0.13.0 | MIT | Loads the solution with Roslyn, maps the change to symbols, follows the references back to test methods | Own figures: selects 30, 36 and 51% on three libraries. A trial by another project: median 214.5 of 290 tests |
| [TUnit Impact](https://tunit.dev/docs/execution/impact) | MIT | Project graph with optional Roslyn calls | Selection per test only for TUnit |
| [dotnet-affected](https://github.com/leonardochaia/dotnet-affected) | MIT | Project graph | Same level as our default |
| [Incrementalist](https://github.com/petabridge/Incrementalist) | Apache-2.0 | Project graph | Same level as our default |

dotnet-tia has effectively one maintainer, is about five months old, and its nightly check of other repositories fails at the moment. A file that is not C# makes it take in all generated code, so a `.razor` change probably narrows little (inference). It was not run here.

[dotnet/sdk #55405](https://github.com/dotnet/sdk/issues/55405) proposes a selection of affected tests in `dotnet test`, only for Microsoft.Testing.Platform. It is open.

Ideas worth taking later: a test that breaks code on purpose and proves that no failing test was left out, a replay over past commits before a decision, and to print the reason for each project that stays whole. The last two exist here.

## What it would cost

A class filter saves only the execution, not the build: `saving = execution x (1 - selected share) - analysis time`.

| Analysis | Time | Label |
|---|---|---|
| Project level | 6 to 7 s, also in a clean clone. 7 to 62 s on a busy computer | measured |
| CodeGraph, new index | 10 to 30 minutes, on a busy computer | measured |
| CodeGraph, sync of 221 and 429 changed files | 142 and 419 s, on a busy computer | measured |
| CodeGraph asked with an index | 174 and 337 s, on a busy computer. No class was narrowed | measured |
| Roslyn, 11 and 21 projects, first time | 8.6 and 30.9 s (dotnet-tia) | read |
| Roslyn on a GitHub runner for GrayMoon | 20 to 80 s | assumed |

For the App tests without the scripts (115 s) and a selected share of 50%, the best case is about 58 s less 20 to 80 s: about 40 s saved to 20 s lost (derived from assumed values).

## The CodeGraph database in GitHub Actions

It works, and a sync is always necessary. Measured with version 1.6.7 on Windows, not in GitHub Actions:

| Test | Sync | New index | Difference |
|---|---|---|---|
| 24 commits, 221 changed files | 142 s | 1,203 s | None: 51,216 symbols and 166,644 references are the same |
| The database of the first test, copied into a new checkout in a different folder, 429 changed files | 419 s | 864 s | The symbols are the same. 38 of 185,613 references are missing |
| Four small files with the special cases below | | | 2 old references stay, 1 new one is missing |

The 38 references all go to GrayMoon methods or types with the names `Contains`, `Enqueue` and `List`. The lines that were examined use the types of .NET with these names, so the new index is wrong there and the sync is right. No real reference was found missing. But a sync does not always give the result of a new index, and a missing reference can leave out a test.

The steps in the README were run once on Windows with a repository of two projects: full index, new clone, restore, `codegraph sync`, `gm-impact run --level class`. It ran 1 of 3 tests, the right one. The restored folder does not count as a change.

Read in the source:

- The size and time of a file are only a first check, and the content hash decides. A new checkout is no problem. File paths are relative.
- Added, changed and deleted files are found. A full index is not necessary.
- References in unchanged files are resolved again when a file adds a **new** name. They are **not** resolved again for an overload in a file that already had the name, for a name with more than 500 links, or when only a type changes. No status field reports this.
- So errors can add up when each job saves the result of its sync. Only the database of a full index may be saved.

Recommendation: use a cache only together with `--level class`, save it only from a full index on `main`, and keep a full suite before the merge. The README has the steps. The cache saves only the time of the index: the class level misses 11 of 36 C# forms and narrowed none of the measured commits (see [selection.md](selection.md)).

## Which design would be right

If the answer changes: use dotnet-tia as an optional external program with a fixed version, attached where the class level selects (`ClassAnalyzer.SelectAsync`), and turn its methods into classes. Each doubt keeps the whole project. The second choice reads the compiled assemblies and their PDB files after the build: no Roslyn in the tool, works with Native AOT, and `.razor` is already compiled. An own Roslyn analysis is the last choice, because it repeats work that exists.

Tests that read source files, about 75 files in `GrayMoon.App.Tests` (text search), need a list of classes that always run in each design.

## What gives more

Move the script tests into a test project of their own, which declares the `.js` files it reads. Then:

- The project level leaves them out when no declared file changed. That needs no new analysis. 13 of the last 60 commits changed any `.js` file (measured).
- In such a run the test step would take about as long as the Worker tests, 150 s in place of 410 to 524 s (derived, not tried).
- The two projects can also run in two jobs.

To check first: which script tests need code of `GrayMoon.App`. This is a change in GrayMoon, so it is only a proposal here.

## When to look again

- The C# tests of one project need more than 180 s in CI without the script tests, or
- another repository has minutes of C# tests in one project and changes mostly `.cs` files.

Then try dotnet-tia first, in a clone without credentials, over the same commits. Go on only if the median selected share by time is 50% or less, the analysis takes 40 s or less, and at least 30% of the commits save 60 s or more.

## Not checked

- dotnet-tia was not run. The sync of CodeGraph was not run on a GitHub runner. The times of others come from their own pages.
- The split of the script tests was not tried.
