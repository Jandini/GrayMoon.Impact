using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrayMoon.Impact.Core.Indexing;

public sealed record RecordedProject(string Project, Dictionary<string, int> Tests,
    Dictionary<string, string[]> Dependencies, string[] Uncertain)
{
    public string[] Theories { get; init; } = [];
}

public sealed record DependencyIndex(int Version, string Root, string Commit, string Configuration,
    string[] Projects, RecordedProject[] Recordings);

public static class IndexStore
{
    public const int Version = 3;

    public static string Location(string root, string configuration)
    {
        var identity = Path.GetFullPath(root) + "\n" + configuration;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GrayMoon", "Impact", "index", key + ".json");
    }

    public static DependencyIndex? Read(string root, string configuration)
    {
        try
        {
            var path = Location(root, configuration);
            if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024 * 1024) return null;
            using var stream = File.OpenRead(path);
            var index = JsonSerializer.Deserialize(stream, IndexJsonContext.Default.DependencyIndex);
            if (index is null || index.Version != Version || !RepoPath.Comparer.Equals(index.Root, root) ||
                index.Configuration != configuration || index.Projects is null || index.Recordings is null ||
                index.Commit is null || index.Commit.Length is not (40 or 64) || !index.Commit.All(char.IsAsciiHexDigit) ||
                index.Recordings.Any(p => p is null || p.Tests is null || p.Dependencies is null || p.Uncertain is null ||
                    p.Tests.Count == 0 || p.Tests.Any(t => t.Value <= 0 || !ValidName(t.Key)) ||
                    p.Dependencies.Any(d => d.Value is null || d.Value.Any(t => !p.Tests.ContainsKey(t))) ||
                    p.Uncertain.Any(t => !p.Tests.ContainsKey(t)) || p.Theories is null || p.Theories.Any(t => !p.Tests.ContainsKey(t))))
                return null;
            return index;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    internal static bool ValidName(string name) =>
        !string.IsNullOrEmpty(name) && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '+');

    internal static void Write(DependencyIndex index)
    {
        var path = Location(index.Root, index.Configuration);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, index, IndexJsonContext.Default.DependencyIndex);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

[JsonSerializable(typeof(DependencyIndex))]
internal sealed partial class IndexJsonContext : JsonSerializerContext;
