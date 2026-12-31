using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Read-only public view of a recorded generation. A null pending
/// count means the inputs could not be compared; it never means current.</summary>
public sealed record IndexGenerationStatus(
    string Id, string TestedHead, int RecordedInputs, long SkippedRows,
    bool EnvironmentMatches, int? PendingInputs, string? ComparisonError);

/// <summary>Keep generation storage and compatibility checks inside Core.
/// Status never creates an index, restores projects, builds or runs tests.</summary>
public static class IndexStatusReader
{
    public static async Task<IndexGenerationStatus?> ReadAsync(
        IProcessGate gate, GitAdapter git, DependencyIndex index, CancellationToken token)
    {
        if (index.Generation is not { } generation) return null;
        var status = new IndexGenerationStatus(generation.Id, generation.TestedHead,
            generation.Inputs.Length, index.Recordings.Sum(p => p.SkippedCounts.Sum(c => (long)c)),
            false, null, null);
        try
        {
            if (!RepoPath.Comparer.Equals(git.Root, index.Root))
                throw new InvalidDataException("Index checkout root differs from the requested repository.");
            var environment = await IndexEnvironment.ReadAsync(gate, git, token).ConfigureAwait(false);
            if (!environment.Matches(generation)) return status;
            status = status with { EnvironmentMatches = true };
            var snapshot = await IndexSnapshot.ReadAsync(git, index.Commit, token).ConfigureAwait(false);
            var delta = snapshot.Delta(generation, explicitBase: false);
            return status with { PendingInputs = delta.Files.Count };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return status with { ComparisonError = ex.Message };
        }
    }
}
