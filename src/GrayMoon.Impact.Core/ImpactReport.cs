using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Running;

namespace GrayMoon.Impact.Core;

/// <summary>What a command does with the plan.</summary>
public enum ImpactMode
{
    /// <summary>Shows the plan without a restore.</summary>
    Analyze,

    /// <summary>Shows the plan of a run.</summary>
    DryRun,
    Run,

    /// <summary>Runs the full suite and compares its failed tests with the plan.</summary>
    Shadow,
}

public sealed record ImpactRequest(ImpactMode Mode, AnalysisRequest Analysis)
{
    /// <summary>The time limit for each test project.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>In CI, an empty change set without a base is probably an error in the workflow.</summary>
    public bool IsCi { get; init; }

    public bool ExperimentalTestSelection { get; init; }
    public bool UseRecordedIndex { get; init; }
}

/// <summary>The final result of a command. The names are stable, because the JSON document contains them.</summary>
public enum ImpactOutcome
{
    /// <summary>The command shows a plan and starts no test.</summary>
    Planned,
    NoChange,
    NoAffectedTests,

    /// <summary>The full suite is necessary, but the project scope has no test project.</summary>
    NoTestProjects,
    Passed,
    TestsFailed,
    BuildOrRunnerFailed,
    PrerequisiteMissing,
    AnalysisFailed,
    Cancelled,

    /// <summary>"doctor" found each prerequisite.</summary>
    Ready,
}

/// <param name="Analysis">Null when the analysis did not end.</param>
/// <param name="Runs">The projects that ended. Null when the command started no test.</param>
/// <param name="Error">Why the command stopped, or null.</param>
public sealed record ImpactReport(
    ImpactRequest Request,
    ImpactOutcome Outcome,
    ImpactExitCode ExitCode,
    AnalysisResult? Analysis,
    IReadOnlyList<ProjectRun>? Runs,
    string? Error,
    TimeSpan AnalysisTime,
    TimeSpan? TestTime);

/// <summary>Gets the progress of a command. The report at the end has all results.</summary>
public interface IProgressObserver
{
    void AnalysisStarted();

    void ProjectStarted(string path, int number, int count);

    void ProjectEnded(ProjectRun run);

    // Optional detailed telemetry; existing consumers remain source-compatible.
    void RecordingProgress(Indexing.IndexRecordingProgress progress) { }
    void SynchronizationStarted() { }
}
