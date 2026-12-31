namespace GrayMoon.Impact.Core.Indexing;

/// <summary>A filtered directory posting uses a separator that cannot occur
/// in a Git path. The binary dictionary and shared scopes retain the key.
/// Simple suffix searches are deliberately recursive and case-insensitive.</summary>
internal static class ResourceDependency
{
    internal static string Prefix(string directory) => directory is "" or "." ? "./" : directory.TrimEnd('/') + "/";
    internal static bool ValidSuffix(string suffix) => suffix.Length is >= 2 and <= 33 &&
        suffix[0] == '.' && suffix[1..].All(char.IsAsciiLetterOrDigit);
    internal static string Search(string directory, string suffix) => Prefix(directory) + "\0" + suffix.ToLowerInvariant();
    internal static IEnumerable<string> Keys(string path)
    {
        yield return path;
        var suffix = Path.GetExtension(path).ToLowerInvariant();
        foreach (var directory in RepoPath.FoldersAbove(path))
        {
            yield return Prefix(directory);
            if (ValidSuffix(suffix)) yield return Search(directory, suffix);
        }
    }

    internal static bool Matches(string key, string path)
    {
        if (RepoPath.Comparer.Equals(key, path)) return true;
        var separator = key.IndexOf('\0');
        var directory = separator < 0 ? key : key[..separator];
        if (!directory.EndsWith('/') || directory != "./" &&
            (path.Length < directory.Length || !RepoPath.Comparer.Equals(path[..directory.Length], directory))) return false;
        return separator < 0 || string.Equals(Path.GetExtension(path), key[(separator + 1)..], StringComparison.OrdinalIgnoreCase);
    }

    internal static string Display(string key) => key.Replace("\0.", "*.", StringComparison.Ordinal);
}
