namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Recording controls. Parallel recording is explicitly opt-in because
/// independent project graphs cannot establish isolation of external resources.</summary>
public sealed record IndexRecordingOptions
{
    public TimeSpan? Timeout { get; init; } = TimeSpan.FromHours(2);
    public bool Resume { get; init; }
    public int Jobs { get; init; } = 1;
}
