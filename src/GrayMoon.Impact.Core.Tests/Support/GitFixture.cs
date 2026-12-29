using System.Diagnostics;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>A real repository in a temporary folder. The Git settings of the person and of the system do not apply.</summary>
public sealed class GitFixture : IDisposable
{
    private readonly TempFolder _folder = new();

    public GitFixture()
    {
        Root = Path.Combine(_folder.Path, "repo");
        Directory.CreateDirectory(Root);
        Git("init", "-q", "-b", "main");

        // The temporary folder of macOS is a link. The tool always works with the root that Git gives.
        Root = Path.GetFullPath(Git("rev-parse", "--show-toplevel").TrimEnd('\r', '\n'));
    }

    public string Root { get; }

    /// <summary>The folder around the repository, for a second working tree or a different repository.</summary>
    public string Outside => Path.GetDirectoryName(Root)!;

    public void Write(string path, string content)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public void Delete(string path) => File.Delete(Path.Combine(Root, path));

    /// <summary>Commits all files and returns the commit id.</summary>
    public string Commit(string message = "change")
    {
        Git("add", "-A");
        Git("commit", "-q", "--allow-empty", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    public string Git(params string[] arguments) => GitIn(Root, arguments);

    public static string GitIn(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] settings =
        [
            "user.name=Test", "user.email=test@example.com", "commit.gpgsign=false", "core.autocrlf=false",
            "core.hooksPath=no-hooks", "protocol.file.allow=always",
        ];
        foreach (var setting in settings)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(setting);
        }

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return process.ExitCode == 0
            ? output.Result
            : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error.Result}");
    }

    public Task<GitAdapter> OpenAsync(string? folder = null) => GitAdapter.OpenAsync(new ProcessGate(), folder ?? Root, default);

    public async Task<ChangeSet> ChangesAsync(string? from = null, string? head = null, bool mergeBase = false) =>
        await (await OpenAsync()).ReadChangeSetAsync(new ComparisonRequest(from, head, mergeBase), default);

    public void Dispose() => _folder.Dispose();
}
