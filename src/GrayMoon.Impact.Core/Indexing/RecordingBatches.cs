using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Bounded batches. Preparation is serial within each batch; all
/// testhosts use private woven snapshots and finish before the next build.</summary>
internal static class RecordingBatches
{
    internal static IEnumerable<IReadOnlyList<(Project Project, int Number, IReadOnlyList<Project> Closure)>> Create(
        IEnumerable<(Project Project, int Number, IReadOnlyList<Project> Closure)> input, int jobs) =>
        input.Chunk(jobs);
}
