using System.Security.Cryptography;
using System.Text;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Project-local method dictionary and compressed file-to-method postings.
/// No dependency owns a test name; names are resolved only for selected methods.</summary>
public sealed class RecordedProject
{
    internal RecordedProject(string project, string[] names, int[] counts,
        Dictionary<string, PostingSet> dependencies, PostingSet uncertain, PostingSet theories,
        PostingSet? resourceUncertain = null, string[]? sources = null,
        int[]? skippedCounts = null, Dictionary<string, ScopeObservation>? scopes = null, string structureSignature = "",
        Dictionary<string, InitializerObservation>? initializers = null)
    {
        Project = project;
        Names = names;
        Counts = counts;
        Dependencies = dependencies;
        Uncertain = uncertain;
        Theories = theories;
        ResourceUncertain = resourceUncertain ?? PostingSet.Encode(names.Length, []);
        Sources = (sources ?? dependencies.Keys.ToArray()).ToHashSet(RepoPath.Comparer);
        SkippedCounts = skippedCounts ?? new int[names.Length];
        Scopes = scopes ?? new(StringComparer.Ordinal);
        StructureSignature = structureSignature;
        Initializers = initializers ?? new(StringComparer.Ordinal);
    }

    public string Project { get; }
    public int TestCount => Names.Length;
    public int DependencyCount => Dependencies.Count;
    public int UncertainCount => Uncertain.Count;
    public int ResourceUncertainCount => ResourceUncertain.Count;
    public long PostingBytes => Dependencies.Values.Sum(p => (long)p.Data.Length) + Uncertain.Data.Length + Theories.Data.Length + ResourceUncertain.Data.Length;
    internal string[] Names { get; }
    internal int[] Counts { get; }
    internal Dictionary<string, PostingSet> Dependencies { get; }
    internal PostingSet Uncertain { get; }
    internal PostingSet Theories { get; }
    internal PostingSet ResourceUncertain { get; }
    internal HashSet<string> Sources { get; }
    internal int[] SkippedCounts { get; }
    internal Dictionary<string, ScopeObservation> Scopes { get; }
    internal string StructureSignature { get; }
    internal Dictionary<string, InitializerObservation> Initializers { get; }

    internal IEnumerable<PostingSet> Lookup(string path)
    {
        if (Dependencies.TryGetValue(path, out var exact)) yield return exact;
        foreach (var folder in RepoPath.FoldersAbove(path))
            if (Dependencies.TryGetValue(folder.Length == 0 ? "./" : folder + "/", out var posting)) yield return posting;
    }

    // Test/support factory; normal recording builds integer postings directly.
    internal static RecordedProject FromNames(string project, Dictionary<string, int> tests,
        Dictionary<string, string[]> dependencies, string[] uncertain, string[]? theories = null)
    {
        var names = tests.Keys.Order(StringComparer.Ordinal).ToArray();
        var ids = names.Select((name, id) => (name, id)).ToDictionary(p => p.name, p => p.id, StringComparer.Ordinal);
        PostingSet Encode(IEnumerable<string> source) =>
            PostingSet.Encode(names.Length, source.Select(name => ids[name]).Distinct().Order());
        return new(project, names, names.Select(name => tests[name]).ToArray(),
            dependencies.ToDictionary(p => p.Key, p => Encode(p.Value), RepoPath.Comparer),
            Encode(uncertain), Encode(theories ?? []));
    }
}

internal sealed record ScopeObservation(string[] Paths, bool ManagedUnknown, bool ResourceUnknown, PostingSet Consumers);

public sealed record DependencyIndex(int Version, string Root, string Commit, string Configuration,
    string[] Projects, RecordedProject[] Recordings)
{
    internal IndexGeneration? Generation { get; init; }
}

public static class IndexStore
{
    public const int Version = 12;

    public static string Location(string root, string configuration)
    {
        var identity = Path.GetFullPath(root) + "\n" + configuration;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GrayMoon", "Impact", "index", key + ".gmi");
    }

    public static DependencyIndex? Read(string root, string configuration) => Read(root, configuration, out _);

    public static DependencyIndex? Read(string root, string configuration, out string? reason)
    {
        var path = Location(root, configuration);
        try
        {
            if (!File.Exists(path))
            {
                reason = File.Exists(Path.ChangeExtension(path, ".json"))
                    ? "Legacy index format; rebuild the index." : "Index file is missing.";
                return null;
            }
            var index = CompactIndexCodec.Read(path);
            if (index.Version != Version || !RepoPath.Comparer.Equals(index.Root, root) ||
                index.Configuration != configuration)
                throw new InvalidDataException("Index version, checkout root or configuration does not match.");
            reason = null;
            return index;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or FormatException or OverflowException)
        {
            reason = ex.Message;
            return null;
        }
    }

    internal static bool ValidName(string name) =>
        !string.IsNullOrEmpty(name) && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '+');

    internal static void Write(DependencyIndex index)
    {
        WriteAt(Location(index.Root, index.Configuration), index);
    }

    internal static void WriteAt(string path, DependencyIndex index)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CompactIndexCodec.Write(temp, index);
            // Validate the exact serialized bytes before replacing a usable index.
            var check = CompactIndexCodec.Read(temp);
            if (check.Commit != index.Commit || check.Root != index.Root || check.Configuration != index.Configuration ||
                check.Recordings.Length != index.Recordings.Length || check.Generation?.Id != index.Generation?.Id)
                throw new InvalidDataException("Index failed read-after-write verification.");
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
