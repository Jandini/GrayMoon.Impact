# GrayMoon.Impact

`gm-impact` selects and runs the .NET test projects that a change can affect. It reads the change from Git and the projects from MSBuild, and starts the tests with `dotnet test`.

A selection is not equal to the full suite. Use `gm-impact` for fast answers while you work and in the first jobs of a pull request, and run the full suite before you merge.

## Requirements

- Git
- A .NET 10 SDK or later
- Test projects that run on VSTest (xUnit, NUnit or MSTest with `Microsoft.NET.Test.Sdk`)
- Only for the experimental `--level class`: [CodeGraph](https://www.npmjs.com/package/@colbymchenry/codegraph) 1.6.7, installed with `npm install --global`, and an index of the repository

`gm-impact doctor` examines all of this and changes nothing.

## Install

The package is not on nuget.org yet. Create it from a clone with PowerShell 7, and install it from the folder:

```
pwsh dev/Pack.ps1
dotnet tool install GrayMoon.Impact --global --prerelease --source artifacts
```

For one repository, use a tool manifest and start the command with `dotnet gm-impact`:

```
dotnet new tool-manifest
dotnet tool install GrayMoon.Impact --prerelease --source <folder of the package>
```

## Use

```
gm-impact analyze                              Show the plan for the changes since HEAD. Starts no build, restore or test.
gm-impact run                                  Run the affected test projects.
gm-impact run --base origin/main --merge-base  Compare with the point where the branch started.
gm-impact run --dry-run                        Show the plan of a run. This can restore projects.
gm-impact run --all                            Run the full suite.
gm-impact run --shadow                         Run the full suite and list each failed test that the plan does not contain.
gm-impact doctor                               Examine Git, the SDK, the projects and CodeGraph.
```

The working tree counts as part of the change: staged, unstaged and untracked files. With `--head <commit>` the tool compares two commits. The working tree must then be at that commit, without changes.

`gm-impact run` executes code of the repository, as `dotnet test` does. `gm-impact analyze` reads the projects with MSBuild, and MSBuild can also execute code of a project file. Do not use the tool on a repository that you do not trust.

| Option | Meaning |
|---|---|
| `--path <folder>` | A folder in the repository. The default is the current folder |
| `--solution <file>` | Use only the projects of this solution, and the projects they refer to |
| `--configuration`, `-c` | The build configuration, for example `Release` |
| `--base <revision>` | Compare with this commit. The default is `HEAD` |
| `--head <revision>` | Compare the base with this commit |
| `--merge-base` | Compare with the merge base of the base and the target |
| `--level project\|class` | `project` is the default. `class` is experimental, see below |
| `--timeout <time>` | The limit for each test project, for example `90s`, `10m` or `1h` |
| `--format auto\|rich\|plain\|json` | `auto` is `rich` in a terminal, and `plain` in CI or for a file |
| `--quiet`, `--verbose`, `--no-color` | Less text, more text, no colors |

`--all`, `--shadow`, `--dry-run` and `--timeout` exist only for `run`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The command succeeded. For `run`, all selected tests passed, or no test is affected |
| 1 | A test failed |
| 2 | The command line is not correct |
| 3 | A prerequisite is missing or not supported, for example Git, the SDK, the base commit or a test project on Microsoft.Testing.Platform |
| 4 | A restore, a build or a test runner failed, or a planned project gave no result |
| 5 | The analysis failed or reached its time limit, and no safe plan exists |
| 130 | You cancelled the command |

`--format json` writes one document to the standard output. [docs/json-output.md](docs/json-output.md) describes it.

## How it selects

1. A changed file belongs to each project that has it as an item (`Compile`, `Content`, `None`, `EmbeddedResource`, `AdditionalFiles`, `Page`, `Protobuf`) and to the projects in the nearest folder above it.
2. The plan contains each test project that refers to one of these projects, directly or through other projects.
3. A file that can change everything selects the full suite: `*.props`, `*.targets`, `*.sln`, `*.slnx`, `*.slnf`, `global.json`, `nuget.config`, `.editorconfig`, `.globalconfig`, a submodule, a deleted project, and each file without an owner. Only `*.md` and `LICENSE*` files without an owner select nothing.

When the tool is not certain, it selects more. When it cannot make a safe plan, it stops with an exit code that is not 0.

[docs/architecture.md](docs/architecture.md) has the details. [docs/evidence/selection.md](docs/evidence/selection.md) has the measurements on real commits.

## Limits

- **Dependencies that no project declares.** The tool sees only what MSBuild sees. A test that reads the source files of a project it does not refer to, starts another program, or reads a file by its path is not selected when that file changes. Declare the files in the test project, and the tool selects it:

  ```xml
  <ItemGroup>
    <None Include="..\Other\**\*.cs" Exclude="..\Other\bin\**;..\Other\obj\**" Visible="false" />
  </ItemGroup>
  ```

- A project reference to a file outside the repository is not examined. The tool gives a warning.
- Only VSTest is supported. A planned test project on Microsoft.Testing.Platform stops the run with exit code 3.
- The change of one central file runs everything, so small repositories and large test projects save little.

### The class level is an experiment

`--level class` asks CodeGraph which test classes use the changed C# code, and starts only these. **It can leave out an affected test, and it does not see that.** CodeGraph 1.6.7 has no link for these forms:

- a call between two parts of a partial type
- a constructor chain, `: this(...)`
- a constant as the default value of a parameter
- an attribute
- a cast, an `is` pattern, a `switch` pattern, and `with` on a cast record
- `typeof`, a generic type argument and a generic constraint
- code in `.razor` files, and links that exist only at run time, for example reflection and dependency injection
- `new` in a file that has a `using` and its `namespace` on the same line

The tool keeps the whole project in each case that it can recognize: a partial type, a changed file that is not C#, a changed or affected test helper, more than 20 changed files, a deleted file, an index that is not complete, and others. In the measured commits of GrayMoon, this was the result almost every time.

The class level changes the index of CodeGraph in your repository (`codegraph sync`) before it asks, except in `analyze`. Two commands at the same time can change the same index.

## Continuous integration

Run the selection first for a fast answer, and keep a job with the full suite that must pass before the merge:

```yaml
on:
  pull_request:
  merge_group:

jobs:
  affected:
    if: github.event_name == 'pull_request'
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v6
        with:
          fetch-depth: 0   # The tool needs the base commit and the history up to the merge base.
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: "10.0.x"
      - run: dotnet tool restore
      - run: dotnet gm-impact run --base "${{ github.event.pull_request.base.sha }}" --merge-base

  # Make this job a required check of the branch.
  full-suite:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v6
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: "10.0.x"
      - run: dotnet test
```

The tool runs the selected test projects one after the other. When your workflow runs all test projects at the same time, the slowest project decides how long it takes. Then the tool saves waiting time only in a change that does not select that project.

Always give `--base` in CI. Without it the tool compares with `HEAD` and finds no change in a clean checkout, so `run` stops with exit code 2.

A new CodeGraph index can take longer than the tests. For `--level class` in CI you can save the folder `.codegraph` in a cache:

1. A job on `main` makes a full index with `codegraph init` and saves it. Put the operating system and the version of CodeGraph in the key.
2. The job of a pull request restores it and runs `codegraph sync`, which indexes only the files that changed.
3. The job of a pull request does not save it. A sync can keep an old reference or miss a new one in rare cases, and such errors add up when each sync starts from the one before. A missing reference can leave out a test, so keep the full suite before the merge.

[What was measured](docs/evidence/roslyn-research.md#the-codegraph-database-in-github-actions). It was not run in GitHub Actions.

## Platforms

The workflow `Build` builds and tests the tool on Windows, Linux and macOS. All tests pass on the three GitHub runners `windows-latest`, `ubuntu-latest` and `macos-latest`.

## Build

```
dotnet build GrayMoon.Impact.slnx
dotnet test GrayMoon.Impact.slnx
```

The tests of the class level need CodeGraph 1.6.7 on the `PATH` or in the folder of the variable `GM_IMPACT_PROVIDER_PATH`. Without it they are skipped on your computer. In CI they fail.

A person starts the workflow `Release` with a version tag on `main`. No other workflow publishes a package. It uses [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing), so the repository holds no key of nuget.org. It needs:

- A policy on nuget.org with the owner `Jandini`, the repository `GrayMoon.Impact` and the workflow file `release.yml`.
- The repository secret `NUGET_USER` with the profile name of the owner of the policy, not the email address.

## Documents

- [Architecture](docs/architecture.md)
- [JSON output](docs/json-output.md)
- [Evidence](docs/evidence/) and [decisions](docs/decisions/)

## License

[MIT](LICENSE)
