# 3. A framework-dependent .NET tool

Date: 2026-12-29. State: proposed. The maintainer decides before the first publication.

**Decision.** The package is one framework-dependent .NET tool for `net10.0`.

**Reason.** A person who runs .NET tests has the SDK. One small package works on each platform. Native AOT starts faster and uses less memory, but the analysis waits for `git` and `dotnet msbuild` almost all the time. It needs one package for each platform and a build on each of them. See [the measurement](../evidence/native-aot.md).

**Result.** The code stays compatible with Native AOT (`IsAotCompatible`), so this can change later without a change of the commands.
