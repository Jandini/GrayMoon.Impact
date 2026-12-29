namespace GrayMoon.Impact.Core.Processes;

/// <summary>
/// Finds a program through PATH only. Windows also looks in the current folder, which can be an untrusted repository
/// with its own git.exe.
/// </summary>
internal static class ProgramLocator
{
    private static readonly string[] Extensions = OperatingSystem.IsWindows() ? [".exe"] : [""];

    public static string? Find(string program, string? searchPath)
    {
        if (Path.IsPathFullyQualified(program))
            return File.Exists(program) ? program : null;

        return Extensions.Select(extension => FindFile(program + extension, searchPath)).FirstOrDefault(path => path is not null);
    }

    /// <summary>Finds a file with this exact name in a folder of PATH.</summary>
    public static string? FindFile(string name, string? searchPath)
    {
        foreach (var entry in (searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var folder = entry.Trim('"');
            if (!Path.IsPathFullyQualified(folder))
                continue;

            var candidate = Path.Combine(folder, name);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
