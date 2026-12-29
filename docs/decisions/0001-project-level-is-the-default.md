# 1. The project level is the default

Date: 2026-12-29. State: historical; experimental provider removed on the POC branch.

**Decision.** `gm-impact` selects whole test projects through the declared project references. The former CodeGraph class-selection experiment was removed. The evidence below describes the historical implementation.

**Reason.** The project references are complete for everything that MSBuild builds. CodeGraph misses 11 of 36 forms of C# code that use a type, and its answer does not show this. A default that can leave out a failing test without a sign is not acceptable.

**Result.** The plan is larger. In a repository with one large test project the tool saves little time. A change of this decision needs measurements with no missed test. See [the evidence](../evidence/selection.md).
