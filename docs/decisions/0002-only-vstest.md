# 2. Only VSTest

Date: 2026-12-29. State: accepted.

**Decision.** The tool starts tests only with VSTest. A planned project on Microsoft.Testing.Platform stops the run with exit code 3 before the first test.

**Reason.** `dotnet test` uses VSTest by default, also without Visual Studio. The other platform has other options for filters and result files, and one mode of it gives exit code 0 and no result file. Without a result file the tool cannot prove that a test ran.
