namespace GrayMoon.Impact.Core.Running;

public enum ProjectRunStatus
{
    Passed,
    TestsFailed,
    BuildFailed,

    /// <summary>The runner ended before it gave all results, or it gave no result.</summary>
    RunnerFailed,
    TimedOut,
}

public sealed record TestCounts(int Total, int Passed, int Failed, int Skipped)
{
    public static TestCounts operator +(TestCounts left, TestCounts right) =>
        new(left.Total + right.Total, left.Passed + right.Passed, left.Failed + right.Failed, left.Skipped + right.Skipped);
}

/// <param name="ClassName">Null when the result file does not give it.</param>
public sealed record TestResult(string Name, string? ClassName, TestResultStatus Status, string? Message)
{
    public string? MethodName { get; init; }
    public Guid? CaseId { get; init; }
}

public enum TestResultStatus
{
    Passed,
    Failed,
    Skipped,
}

/// <param name="Path">The project file.</param>
/// <param name="ExitCode">The exit code of "dotnet test", or null after a time limit.</param>
/// <param name="Counts">Null when no result file gave a count.</param>
/// <param name="Tests">All results, in ordinal order of their names.</param>
/// <param name="Message">Why the project has no complete result, or null.</param>
/// <param name="Output">The output of "dotnet test".</param>
public sealed record ProjectRun(
    string Path,
    ProjectRunStatus Status,
    int? ExitCode,
    TestCounts? Counts,
    IReadOnlyList<TestResult> Tests,
    string? Message,
    TimeSpan Duration,
    string Output);
