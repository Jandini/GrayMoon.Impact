using System.Security.Cryptography;
using System.Text;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>A local, immutable-by-identity clean baseline cache for sibling
/// worktrees in the same Git common directory. Never share a dirty generation.</summary>
internal static class IndexReuse
{
    private static string Location(IndexEnvironment environment, string configuration, string commit)
    {
        var repository = OperatingSystem.IsWindows() ? environment.Repository.ToUpperInvariant() : environment.Repository;
        var identity = string.Join("\n", repository, configuration, commit, environment.Identity);
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(Path.GetDirectoryName(IndexStore.Location(environment.Repository, configuration))!, "baselines", name + ".gmi");
    }

    internal static bool Complete(DependencyIndex index) => index.Recordings.Length > 0 &&
        index.Recordings.Length == index.Projects.Length &&
        index.Recordings.Select(p => p.Project).ToHashSet(RepoPath.Comparer).SetEquals(index.Projects);

    internal static DependencyIndex? Read(string root, string configuration, string commit, IndexEnvironment environment)
    {
        try
        {
            var path = Location(environment, configuration, commit);
            if (!File.Exists(path)) return null;
            var index = CompactIndexCodec.Read(path);
            if (index.Commit != commit || index.Configuration != configuration || !Complete(index) ||
                !environment.Matches(index.Generation) || index.Generation is not { Inputs.Length: 0 } generation ||
                generation.TestedHead != commit) return null;
            return index with { Root = root };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    internal static void Save(DependencyIndex index, IndexEnvironment environment)
    {
        if (!Complete(index) || !environment.Matches(index.Generation) ||
            index.Generation is not { Inputs.Length: 0 } generation || generation.TestedHead != index.Commit)
            return;
        IndexStore.WriteAt(Location(environment, index.Configuration, index.Commit), index);
    }

    internal static FileStream Lease(string root, string configuration)
    {
        var path = IndexStore.Location(root, configuration);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path + ".record.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new ImpactException(ImpactExitCode.Analysis, "Another index writer is active for this checkout and configuration.", ex);
        }
    }
}
