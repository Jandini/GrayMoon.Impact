using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Deterministic batches of disjoint compilation closures. This
/// prevents known shared project build outputs from being used concurrently.
/// External state is not modeled: callers must opt in to concurrency.</summary>
internal static class RecordingBatches
{
    internal static IEnumerable<IReadOnlyList<(Project Project, int Number, IReadOnlyList<Project> Closure)>> Create(
        IEnumerable<(Project Project, int Number, IReadOnlyList<Project> Closure)> input, int jobs)
    {
        var remaining = input.ToList();
        while (remaining.Count > 0)
        {
            var used = new HashSet<string>(RepoPath.Comparer);
            var batch = new List<(Project Project, int Number, IReadOnlyList<Project> Closure)>();
            for (var i = 0; i < remaining.Count && batch.Count < jobs;)
            {
                var item = remaining[i];
                if (item.Closure.Any(p => used.Contains(p.Path))) { i++; continue; }
                batch.Add(item);
                used.UnionWith(item.Closure.Select(p => p.Path));
                remaining.RemoveAt(i);
            }
            yield return batch;
        }
    }
}
