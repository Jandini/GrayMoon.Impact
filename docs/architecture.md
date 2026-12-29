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
    end
    CMD --> PIPE
    GIT --> GATE[ProcessGate]
    READ --> GATE
    RUN --> GATE
    GATE --> EXT["git, dotnet"]
```

| Folder in Core | Responsibility |
|---|---|
| `Git` | The change set, the project files and a fingerprint of the working tree |
| `Projects` | Reads the projects with `dotnet msbuild -getItem -getProperty`, and restores them when a run needs it |
| `Selection` | The rules. They start no program. `ProjectSelector` also reads no file |
| `Analysis` | Connects the change, the projects and the rules |
| `Running` | Starts `dotnet test`, reads the TRX files and compares a shadow run with the plan |
| `Doctor` | The checks of `gm-impact doctor` |
| `Processes` | `ProcessGate`, the only place that starts a program |

## A run

1. `GitAdapter` reads the change set. A renamed file is one deleted and one added file. `git diff` works on a copy of the Git index, because it would write the index of the person.
2. `ProjectReader` reads each project file of the repository, once for each target framework. A run restores the projects without a current restore first. The restore of a project also restores its references, so the tool restores only the projects that no other of them refers to, and then those that are still not restored.
3. `ProjectSelector` finds the owners of each changed file and follows the project references in reverse to the test projects.
4. The tool reads the change set and the fingerprint again. When a file changed, it repeats the analysis. When the files do not stay the same, analysis fails explicitly. With `--head`, a change is an error with exit code 3.
5. `TestRunner` starts `dotnet test` once for each test project, one after the other. It reads the TRX files, not the text of the output.

`analyze` stops after step 4 and never restores. A dry run also stops after step 4, but it can restore.

## Rules that keep a plan safe

- **More is safe, less is not.** An unknown file, a file of a project outside the scope and a central file select the full suite.
- **A result needs proof.** `dotnet test` can exit with 0 and start nothing. A planned project without a TRX file or without a test is `runnerFailed` and gives exit code 4.
- **A failure never looks like a success.** Each `ImpactException` has the exit code for its kind of failure. An unexpected error gives 4 or 5.
- **One report.** `ReportDocument` is the JSON document, and the text formats show the same object.

## External programs

`ProcessGate` starts all programs with a list of arguments and never through a shell. It limits the output, applies the time limit, and stops the program with all its child programs. On Windows it uses a job object. On Linux and macOS it stops the process tree, and it can miss a program whose parent already ended.

Text from the repository and from other programs can contain control characters. `TextCleaner` removes them before the text reaches the report.

## Shadow run

`run --shadow` makes the plan, runs the full suite without a filter, and compares. A failed test outside the plan is a missed test. This is the measurement for each new rule. [evidence/selection.md](evidence/selection.md) has the results.

Project membership determines the verdict even if class metadata is missing.

## Version and package

GitVersion gives one version, and `dev/Pack.ps1` uses it for the package and the assembly. A local build has the version `0.0.0-local`. The package is a .NET tool for `net10.0`. [evidence/native-aot.md](evidence/native-aot.md) compares it with a Native AOT program, and the code has no trim or AOT warning.

## Tests

The tests create real Git repositories and real projects in temporary folders, and start the real SDK. This is slow, and it is the reason that they find changes in these programs.
