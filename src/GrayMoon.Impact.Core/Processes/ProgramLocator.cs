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

        foreach (var entry in (searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var folder = entry.Trim('"');
            if (!Path.IsPathFullyQualified(folder))
                continue;

            foreach (var extension in Extensions)
            {
                var candidate = Path.Combine(folder, program + extension);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
