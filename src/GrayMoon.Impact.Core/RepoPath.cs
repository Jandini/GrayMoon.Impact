namespace GrayMoon.Impact.Core;

/// <summary>Paths relative to the root of the working tree, with "/" as Git writes them. The root folder is "".</summary>
public static class RepoPath
{
    /// <summary>
    /// How this system compares file names. Git and MSBuild can write the same file with different letter case on
    /// Windows and macOS.
    /// </summary>
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public static string FolderOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    public static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>The folder of the path and each folder above it, the nearest first, with the root as the last one.</summary>
    public static IEnumerable<string> FoldersAbove(string path)
    {
        var folder = path;
        do
        {
            folder = FolderOf(folder);
            yield return folder;
        }
        while (folder.Length > 0);
    }

    /// <summary>The relative path, or null when the file is not below the root.</summary>
    public static string? FromFull(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(root, Path.GetFullPath(fullPath));
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;

        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    public static string ToFull(string root, string path) => Path.GetFullPath(Path.Combine(root, path));
}
