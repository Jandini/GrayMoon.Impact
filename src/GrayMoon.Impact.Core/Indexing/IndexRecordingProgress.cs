namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Informational events only. Test counts describe collector callbacks,
/// not TRX rows or distinct methods. The final index remains authoritative.</summary>
public enum IndexRecordingPhase
{
    Discovering,
    Building,
    EvaluatingOutputs,
    CopyingOutputs,
    Weaving,
    Ready,
    RecordingTests,
    Reconciling,
    ProjectCompleted,
    ProjectResumed,
    ProjectFailed,
    Validating,
    WritingIndex,
    Completed,
    ExecutingTests,
}

public sealed record IndexRecordingProgress(IndexRecordingPhase Phase)
{
    public string? Project { get; init; }
    public int ProjectNumber { get; init; }
    public int ProjectCount { get; init; }
    public int RecordedProjects { get; init; }
    public int FailedProjects { get; init; }
    public int RecordedMethods { get; init; }
    public int? CasesStarted { get; init; }
    public int? CasesCompleted { get; init; }
    public string? Detail { get; init; }
    public string? CurrentTest { get; init; }
    public int ActiveProjects { get; init; }
}
