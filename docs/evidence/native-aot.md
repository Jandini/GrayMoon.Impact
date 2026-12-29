# Evidence: .NET tool compared with Native AOT

Date: 2026-12-29. Windows 11, SDK 10.0.401, the same code for both programs, a computer without other heavy work. The analysis is that of one changed file in a copy of GrayMoon with 9 projects.

| | .NET tool (needs the .NET runtime) | Native AOT |
|---|---|---|
| Package | 1.0 MB, one for all platforms | 4.2 MB as a zip file, one for each platform |
| On the disk | 4.4 MB | 10.5 MB |
| `--version`, median of 10 | 164 ms | 28 ms |
| `--version`, memory | 24 MB | 7 MB |
| `analyze`, median of 5 | 6.9 s | 5.9 s |
| `analyze`, memory | 57 MB | 28 MB |

The memory is the highest value of the program itself, without the `git` and `dotnet` processes that it starts.

**Recommendation: the .NET tool.** Native AOT saves about one second of an analysis, and the tests take minutes. A person who runs .NET tests has the SDK. The maintainer makes the choice: [decision 0003](../decisions/0003-framework-dependent-tool.md).

## Notes

- The build with Native AOT has no trim or AOT warning, so the choice can change later.
- The default compiler package 10.0.12 stops the restore because of the advisory GHSA-p3jp-9v83-76w9. The measurement used 10.0.16.

## Not checked

- Linux and macOS.
- The tests do not run against the Native AOT program.
