# Architecture

`gm-impact` is one command line program with two production projects.

- `GrayMoon.Impact.Cli` has the commands, the options and the output formats.
- `GrayMoon.Impact.Core` has everything else. It does not know Spectre.Console or System.CommandLine.

```mermaid
flowchart LR
    subgraph Cli["GrayMoon.Impact.Cli"]
        CMD[Commands] --> REN["Report and formats<br/>rich, plain, json"]
    end
    subgraph CoreLib["GrayMoon.Impact.Core"]
        PIPE[ImpactPipeline] --> AN[ImpactAnalyzer]
        PIPE --> RUN[TestRunner]
        AN --> GIT[GitAdapter]
        AN --> READ[ProjectReader]
        AN --> SEL[ProjectSelector]
        AN --> CLS[ClassAnalyzer]
        CLS --> CG[CodeGraphAdapter]
    end
    CMD --> PIPE
    GIT --> GATE[ProcessGate]
    READ --> GATE
    CG --> GATE
    RUN --> GATE
    GATE --> EXT["git, dotnet,<br/>codegraph"]
```

| Folder in Core | Responsibility |
|---|---|
| `Git` | The change set, the project files and a fingerprint of the working tree |
| `Projects` | Reads the projects with `dotnet msbuild -getItem -getProperty`, and restores them when a run needs it |
| `Selection` | The rules. They start no program. `ProjectSelector` also reads no file |
| `Analysis` | Connects the change, the projects and the rules, and does the class level |
| `Provider` | CodeGraph 1.6.7, only for the class level |
| `Running` | Starts `dotnet test`, reads the TRX files and compares a shadow run with the plan |
| `Doctor` | The checks of `gm-impact doctor` |
| `Processes` | `ProcessGate`, the only place that starts a program |

## A run

1. `GitAdapter` reads the change set. A renamed file is one deleted and one added file. `git diff` works on a copy of the Git index, because it would write the index of the person.
2. `ProjectReader` reads each project file of the repository, once for each target framework. A run restores the projects without a current restore first. The restore of a project also restores its references, so the tool restores only the projects that no other of them refers to, and then those that are still not restored.
3. `ProjectSelector` finds the owners of each changed file and follows the project references in reverse to the test projects.
4. With `--level class`, `ClassAnalyzer` removes test classes from this plan.
5. The tool reads the change set and the fingerprint again. When a file changed, it repeats the analysis. When the files do not stay the same, the plan is the full suite. With `--head`, a change is an error with exit code 3.
6. `TestRunner` starts `dotnet test` once for each test project, one after the other. It reads the TRX files, not the text of the output.

`analyze` stops after step 5 and never restores. A dry run also stops after step 5, but it can restore.

## Rules that keep a plan safe

- **More is safe, less is not.** An unknown file, a file of a project outside the scope and a central file select the full suite.
- **A result needs proof.** `dotnet test` can exit with 0 and start nothing. A planned project without a TRX file or without a test is `runnerFailed` and gives exit code 4. The same is true for a planned class without a result.
- **A failure never looks like a success.** Each `ImpactException` has the exit code for its kind of failure. An unexpected error gives 4 or 5.
- **One report.** `ReportDocument` is the JSON document, and the text formats show the same object.

## External programs

`ProcessGate` starts all programs with a list of arguments and never through a shell. It limits the output, applies the time limit, and stops the program with all its child programs. On Windows it uses a job object. On Linux and macOS it stops the process tree, and it can miss a program whose parent already ended.

Text from the repository and from other programs can contain control characters. `TextCleaner` removes them before the text reaches the report.

## The class level

CodeGraph answers with test files, and the tool changes them to a filter for `dotnet test`. The class level only removes classes from the projects that the project level selected. It never adds a project.

A project stays whole when one of the rules in `ClassAnalyzer.FindReason` or `DecideAsync` applies. [json-output.md](json-output.md#codes) lists the reason codes. These facts about CodeGraph 1.6.7 are the cause of the rules that are not obvious:

- It recognizes a test file by its name and folder. A file such as `App.Tests/Merge.cs` is left out without a sign, so the tool gives the folders of the test projects with `--filter`.
- The search stops at a test file. A changed test helper returns only itself, so a file that is not only test classes, or whose class another test file names, keeps the project whole.
- The default search depth of 5 cuts long call chains without a sign, so the tool uses the number of files as the depth.
- A deleted file, a project file and an unknown path give an empty answer with exit code 0. An empty answer never means "no test".
- The status lists at most 50 files over the size limit, so the tool also compares their number.
- Only version 1.6.7 is accepted. The missed forms are measured for this version, and `CSharpFormTests` fails when they change.

These rules cannot see a link that CodeGraph does not have. This is why the class level is an experiment. The list of the known forms is in the [README](../README.md#the-class-level-is-an-experiment).

## Shadow run

`run --shadow` makes the plan, runs the full suite without a filter, and compares. A failed test outside the plan is a missed test. This is the measurement for each new rule. [evidence/selection.md](evidence/selection.md) has the results.

A failed test is `unknown` when the result file does not give its class, because the tool then cannot compare it with a class plan.

## Version and package

GitVersion gives one version, and `dev/Pack.ps1` uses it for the package and the assembly. A local build has the version `0.0.0-local`. The package is a .NET tool for `net10.0`. [evidence/native-aot.md](evidence/native-aot.md) compares it with a Native AOT program, and the code has no trim or AOT warning.

## Tests

The tests create real Git repositories and real projects in temporary folders, and start the real SDK. The tests of the class level start the real CodeGraph. This is slow, and it is the reason that they find changes in these programs.
