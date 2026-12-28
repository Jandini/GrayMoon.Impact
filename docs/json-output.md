# JSON output

`--format json` writes one JSON document to the standard output, also when the command fails. Progress goes to the standard error output. With exit code 2 (the command line is not correct) there is no document.

A new property can appear at any time, so ignore properties that you do not know. The number `schemaVersion` changes when a property is removed or gets another meaning. Codes are stable. The texts in `message` are not.

All paths are relative to the root of the repository and use `/`.

## Document

| Property | Value |
|---|---|
| `schemaVersion` | `1` |
| `toolVersion` | The version of `gm-impact` |
| `command` | `analyze`, `run` or `doctor` |
| `outcome` | See [Outcomes](#outcomes) |
| `exitCode` | The exit code of the process |
| `level` | `project` or `class` |
| `comparison` | `base` and `head` (commits), `target` (`workingTree` or `commit`) and `mergeBase` (true or false), or null |
| `projectScope` | `solution`, and the numbers `projects`, `testProjects` and `otherProjects` (project files outside the scope), or null |
| `changedFiles` | One entry for each changed file, see below |
| `fullSuite` | True when the plan contains all test projects of the scope |
| `reasons` | Why the plan is the full suite: a list of `code` and `path` |
| `projects` | The test projects of the plan |
| `provider` | `codegraph` and its version, or null when the tool did not use it |
| `classLevel` | Only with `--level class`, see below |
| `execution` | The test runs, or null when no test started |
| `checks` | Only for `doctor`: a list of `name`, `status` (`ok`, `note`, `warning` or `failed`) and `message` |
| `diagnostics` | A list of `severity` (`warning` or `error`), `code`, `path` and `message` |
| `timingsMs` | `analysis` and `tests` in milliseconds |

### Changed file

| Property | Value |
|---|---|
| `path` | The path of the file |
| `change` | `added`, `modified` or `deleted`. A renamed file is one deleted and one added file |
| `effect` | `tests` (selects test projects), `noTests` (its projects have no test project), `inert` (cannot change a test) or `fullSuite` |
| `reason` | The reason code for `fullSuite`, or null |
| `owners` | The projects the file belongs to |
| `testProjects` | The test projects that this file selects |

### Class level

| Property | Value |
|---|---|
| `experimental` | Always true |
| `indexUpdated` | The command changed the index of CodeGraph |
| `message` | Why CodeGraph gave no answer, or null |
| `projects` | One entry for each project of the plan: `project`, `classes` (null for the whole project), `reason` (why it is the whole project) and `reasonPath` |

### Execution

| Property | Value |
|---|---|
| `counts` | `total`, `passed`, `failed` and `skipped` of all projects, or null |
| `missedTests` | Only for `--shadow`: the failed tests that the plan does not contain, with `project`, `className` and `name` |
| `projects` | One entry for each project that ended |

A project entry has `path`, `inPlan` (false only in a shadow run), `status`, `exitCode`, `counts`, `failedTests`, `message` and `durationMs`. The `status` is `passed`, `testsFailed`, `buildFailed`, `runnerFailed` or `timedOut`. A failed test has `name`, `className`, `message` and `verdict`. In a shadow run the verdict is `included`, `missed` or `unknown`.

## Outcomes

| Outcome | Exit code | Meaning |
|---|---|---|
| `planned` | 0 | The command shows a plan and starts no test |
| `noChange` | 0 | The comparison has no changed file |
| `noAffectedTests` | 0 | No test project is affected |
| `noTestProjects` | 0 | The full suite is necessary, but the scope has no test project |
| `passed` | 0 | All started tests passed |
| `ready` | 0 | `doctor` found each prerequisite |
| `testsFailed` | 1 | A test failed |
| `prerequisiteMissing` | 3 | A prerequisite is missing or not supported |
| `buildOrRunnerFailed` | 4 | A restore, a build or a runner failed, or a planned project gave no result |
| `analysisFailed` | 5 | No safe plan exists |
| `cancelled` | 130 | You cancelled the command |

When one project has failed tests and another one did not build, the outcome is `buildOrRunnerFailed`.

## Codes

Reasons for the full suite, in `reasons` and `changedFiles`:

| Code | Meaning |
|---|---|
| `central-file` | The file can change each project |
| `no-owner` | No project has the file |
| `owner-outside-scope` | The file belongs to a project outside `--solution` |
| `project-deleted` | A project file was deleted |
| `submodule-changed` | A submodule changed |
| `files-changed` | The files changed again and again during the analysis |

Reasons for a whole project, in `classLevel`:

| Code | Meaning |
|---|---|
| `provider-error` | CodeGraph is not installed, failed or gave an answer that the tool cannot read |
| `provider-version` | CodeGraph has a version other than 1.6.7 |
| `index-not-usable`, `index-incomplete` | The index is missing or belongs to another folder, or it is not complete |
| `file-over-limit` | CodeGraph did not read a C# file because of its size |
| `file-deleted`, `not-csharp`, `path-not-supported` | CodeGraph cannot answer for this changed file |
| `partial-type` | The file has a partial type |
| `support-file-changed`, `support-file-affected` | A changed or affected file of a test project is not only test classes, so other tests can use it |
| `class-not-certain` | The tool cannot tell which classes the file contains |
| `no-provider-tests` | CodeGraph returned no test for the changes of this project |
| `mtp-project` | The project uses Microsoft.Testing.Platform |
| `too-many-files` | More than 20 changed files affect the project |
| `filter-too-long` | The filter would be too long for the command line |

Warnings, in `diagnostics`:

| Code | Meaning |
|---|---|
| `project-not-restored` | `analyze` reads a project without a current restore, so the plan can be incomplete |
| `reference-not-found`, `reference-outside-repository` | The tool cannot follow this project reference |
| `test-packages-indirect` | The project has tests, but `dotnet test` starts none of them |
| `mtp-not-supported`, `mtp-without-tests` | The project uses Microsoft.Testing.Platform |

## Example

A change in `Price.cs` makes a test fail. The times are examples.

```json
{
  "schemaVersion": 1,
  "toolVersion": "0.1.0",
  "command": "run",
  "outcome": "testsFailed",
  "exitCode": 1,
  "level": "project",
  "comparison": {
    "base": "39adecfcdb4c1e50403dd4ce76b107634f7cc730",
    "head": "39adecfcdb4c1e50403dd4ce76b107634f7cc730",
    "target": "workingTree",
    "mergeBase": false
  },
  "projectScope": {
    "solution": null,
    "projects": 2,
    "testProjects": 1,
    "otherProjects": 0
  },
  "changedFiles": [
    {
      "path": "src/Shop/Price.cs",
      "change": "modified",
      "effect": "tests",
      "reason": null,
      "owners": [
        "src/Shop/Shop.csproj"
      ],
      "testProjects": [
        "src/Shop.Tests/Shop.Tests.csproj"
      ]
    }
  ],
  "fullSuite": false,
  "reasons": [],
  "projects": [
    "src/Shop.Tests/Shop.Tests.csproj"
  ],
  "provider": null,
  "classLevel": null,
  "execution": {
    "counts": {
      "total": 2,
      "passed": 1,
      "failed": 1,
      "skipped": 0
    },
    "missedTests": null,
    "projects": [
      {
        "path": "src/Shop.Tests/Shop.Tests.csproj",
        "inPlan": true,
        "status": "testsFailed",
        "exitCode": 1,
        "counts": {
          "total": 2,
          "passed": 1,
          "failed": 1,
          "skipped": 0
        },
        "failedTests": [
          {
            "name": "Shop.Tests.PriceTests.Adds",
            "className": "Shop.Tests.PriceTests",
            "message": "Assert.Equal() Failure: Values differ\nExpected: 5\nActual:   -1",
            "verdict": null
          }
        ],
        "message": null,
        "durationMs": 5210
      }
    ]
  },
  "checks": null,
  "diagnostics": [],
  "timingsMs": {
    "analysis": 4120,
    "tests": 5302
  }
}
```
