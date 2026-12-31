# GrayMoon.Impact

`gm-impact` selects and runs the .NET test projects that a change can affect. It reads the change from Git and the projects from MSBuild, and starts the tests with `dotnet test`.

A selection is not equal to the full suite. Use `gm-impact` for fast answers while you work and in the first jobs of a pull request, and run the full suite before you merge.

## Requirements

- Git
- A .NET 10 SDK or later
- Test projects that run on VSTest (xUnit, NUnit or MSTest with `Microsoft.NET.Test.Sdk`)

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

### Install the current checkout for development

From the repository, with PowerShell 7.3 or later and .NET 10:

```powershell
pwsh ./dev/Install.ps1
gm-impact --version
```

The script publishes a uniquely versioned, framework-dependent executable directly
into `~/.graymoon/impact/dev`, verifies it, and registers its directory on the
user PATH (Windows) or PowerShell profile (Linux/macOS). No NuGet tool package,
local package source or tool manifest is required. Normal build dependency restore
still uses the existing NuGet configuration. Run the script again after editing
the source, including uncommitted changes. An existing published development
build is replaced only after the new build has been verified.

Run `./dev/Install.ps1` from an existing PowerShell 7 session to use the updated
PATH immediately, or open a new terminal after `pwsh ./dev/Install.ps1`. On
Linux/macOS, add `export PATH="$HOME/.graymoon/impact/dev:$PATH"` to your shell
startup file if using bash or zsh rather than PowerShell. The development build
is separate from any NuGet-installed release; its directory takes precedence in
PATH where possible. If another executable shadows it, the installer warns you.
To remove the development installation, delete `~/.graymoon/impact/dev` and remove
its PATH entry or the marked PowerShell profile block. Official release packaging
with `dev/Pack.ps1` is unchanged.

## Experimental recorded dependency index (POC)

From a clean, committed checkout:

```powershell
gm-impact index
gm-impact status
# Make an edit:
gm-impact analyze --indexed --format json
gm-impact run --indexed
gm-impact run --indexed --shadow
```

Indexing shows live recording progress in interactive terminals: project count,
current phase, elapsed time, instrumented assembly counts, and completed test
case callbacks. A first recording has no reliable total or ETA; callbacks are
not necessarily one-to-one with result rows or test methods. Redirected output
and CI use plain phase messages and a heartbeat every ten seconds.

```powershell
gm-impact index --progress plain # stable non-interactive progress
gm-impact index --no-progress    # original concise messages, no live telemetry
gm-impact index --no-color       # no colors
```

Progress is written to stderr. Recording phase timings and the overall elapsed
time are displayed in seconds, minutes and hours; JSON run reports retain numeric
millisecond timings. The final stdout summary and index path are unchanged. This is diagnostic telemetry only, not a change to the index format.

Successful projects are checkpointed locally after validation. An interrupted or
failed recording leaves the previously published index unchanged. To resume the
same clean checkout, configuration, commit and tool/SDK identity:

```powershell
gm-impact index --resume --timeout 90m
gm-impact index --resume --jobs 2
```

A normal index starts fresh. Each build and instrumented test execution has a
two-hour default limit, configurable with `--timeout`. Resume is explicit:
ignored files, external datasets, environment settings and floating dependency
versions must also remain unchanged; use a fresh index if any changed.
Parallel recording is opt-in (1–16 jobs). Each batch builds and weaves its
projects sequentially into private snapshots, then runs their instrumented test
hosts concurrently. No recorder-initiated build overlaps a batch's test
execution. This permits shared project references without concurrent build-output
writes. Tests in each host remain serial. Only enable parallelism for suites
known to isolate mutable external resources, shared files and machine-wide
state. Progress includes the last reported active test, sampled once per
second. Per-project timings exclude waiting for other projects to be prepared;
the overall elapsed time includes it. No recording-format change.

Indexing builds and weaves private copies of net10.0 xUnit/VSTest test outputs,
records test-to-source-file and supported file-access dependencies, and writes
a local, checkout/configuration-specific index. The indexed fast path uses Git
and the index without building, weaving or invoking MSBuild for analysis.
Normal filtered runs compile as needed and use unmodified assemblies.
Use the same configuration for index and run. After committing, use
`--base <recorded-commit>` or refresh the index.

The POC requires complete recording coverage across the test-project inventory
for the fast path. Incomplete recordings, added/deleted/unknown files and
unsupported frameworks fall back to the original project selector. It is
opt-in and does not prove future reachability: new branches, DI registration
changes, shared state and external calls can invalidate historical evidence.
Run the full suite before merging. See
[recorded dependency index](docs/design/recorded-dependency-index.md).

## Use

```
gm-impact analyze                              Show the plan for the changes since HEAD. Starts no build, restore or test.
gm-impact run                                  Run the affected test projects.
gm-impact run --base origin/main --merge-base  Compare with the point where the branch started.
gm-impact run --dry-run                        Show the plan of a run. This can restore projects.
gm-impact run --all                            Run the full suite.
gm-impact run --shadow                         Run the full suite and list each failed test that the plan does not contain.
gm-impact doctor                               Examine Git, the SDK, the projects and VSTest.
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
3. A file that can change everything selects the full suite: `*.props`, `*.targets`, `*.sln`, `*.slnx`, `*.slnf`, `global.json`, `nuget.config`, `.editorconfig`, `.globalconfig`, a submodule, a deleted file with unknown historical ownership, and each file without an owner. Only non-deleted `*.md` and `LICENSE*` files without an owner select nothing.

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

## Platforms

The workflow `Build` builds and tests the tool on Windows, Linux and macOS. The workflow targets the three GitHub runners `windows-latest`, `ubuntu-latest` and `macos-latest`.

## Build

```
dotnet build GrayMoon.Impact.slnx
dotnet test GrayMoon.Impact.slnx
```

A person starts the workflow `Release` with a version tag on `main`. No other workflow publishes a package. It uses [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing), so the repository holds no key of nuget.org. It needs:

- A policy on nuget.org with the owner `Jandini`, the repository `GrayMoon.Impact` and the workflow file `release.yml`.
- The repository secret `NUGET_USER` with the profile name of the owner of the policy, not the email address.

## Documents

- [Architecture](docs/architecture.md)
- [JSON output](docs/json-output.md)
- [Evidence](docs/evidence/) and [decisions](docs/decisions/)

## License

[MIT](LICENSE)


### Continuous recorded indexing (experimental V10)

Bootstrap with `gm-impact index` (or `gm-impact run --all --indexed`). Then use `gm-impact run --indexed` during development: selected tests execute once under instrumentation, and passing reconciled evidence is synchronized transactionally. Repeat unchanged inputs without executing tests again. Compatible sibling worktrees can inherit a clean baseline from the same Git common directory and commit. `gm-impact analyze --indexed` stays read-only; `gm-impact status` reports the generation and pending changes. Structural changes widen recording, failures retain previous evidence, and partial recordings retain historical links conservatively. V9 indexes require a one-time V10 rebuild. See [the design and limitations](docs/design/differential-indexing.md). Continue to run the full suite before merging.
