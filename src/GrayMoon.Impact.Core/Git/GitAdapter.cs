using System.Security.Cryptography;
using System.Text;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Git;

/// <summary>Reads the repository. No command here changes the branch, the Git index or the history, or uses the network.</summary>
public sealed class GitAdapter
{
    internal static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(60);

    private const string SubmoduleMode = "160000";
    private const string ProviderFolder = ".codegraph/";

    /// <summary>
    /// A Git hook gives its own repository in these variables. The tool finds the repository from the folder instead.
    /// Without optional locks, Git does not write the Git index to store fresh file times.
    /// </summary>
    private static readonly Dictionary<string, string?> Variables = new()
    {
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["LC_ALL"] = "C",
        ["GIT_DIR"] = null,
        ["GIT_WORK_TREE"] = null,
        ["GIT_COMMON_DIR"] = null,
        ["GIT_INDEX_FILE"] = null,
        ["GIT_PREFIX"] = null,
        ["GIT_OBJECT_DIRECTORY"] = null,
        ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = null,
        ["GIT_NAMESPACE"] = null,
        ["GIT_EXTERNAL_DIFF"] = null,
        ["GIT_LITERAL_PATHSPECS"] = null,
        ["GIT_GLOB_PATHSPECS"] = null,
        ["GIT_NOGLOB_PATHSPECS"] = null,
        ["GIT_ICASE_PATHSPECS"] = null,
    };

    private readonly IProcessGate _gate;

    private GitAdapter(IProcessGate gate, string root)
    {
        _gate = gate;
        Root = root;
    }

    /// <summary>The full path of the root of the working tree.</summary>
    public string Root { get; }

    internal async Task<string> CommonDirectoryAsync(CancellationToken token)
    {
        var result = await RunAsync(["rev-parse", "--path-format=absolute", "--git-common-dir"], token).ConfigureAwait(false);
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.Output))
            throw new ImpactException(ImpactExitCode.Prerequisite, "Cannot identify the common Git directory.");
        return Path.GetFullPath(result.Output.TrimEnd('\r', '\n'));
    }

    public static async Task<GitAdapter> OpenAsync(IProcessGate gate, string folder, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The folder '{folder}' does not exist.");

        var result = await RunAsync(gate, folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
        var root = result.Output.TrimEnd('\r', '\n');
        if (!result.Succeeded || root.Length == 0)
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The folder '{folder}' is not in the working tree of a Git repository. {FirstLine(result.Error)}".TrimEnd());

        return new GitAdapter(gate, Path.GetFullPath(root));
    }

    /// <summary>
    /// Gives the path of a file below <see cref="Root"/>, also when the person reached its folder through a link.
    /// A file outside this working tree keeps its path.
    /// </summary>
    public async Task<string> ResolveFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(fullPath);
        if (!Directory.Exists(folder))
            return fullPath;

        var result = await RunAsync(_gate, folder, ["rev-parse", "--show-toplevel", "--show-prefix"], cancellationToken).ConfigureAwait(false);
        var lines = result.Output.ReplaceLineEndings("\n").Split('\n');
        return result.Succeeded && lines.Length >= 2 && RepoPath.Comparer.Equals(Path.GetFullPath(lines[0]), Root)
            ? RepoPath.ToFull(Root, lines[1] + Path.GetFileName(fullPath))
            : fullPath;
    }

    public async Task<ChangeSet> ReadChangeSetAsync(ComparisonRequest request, CancellationToken cancellationToken)
    {
        if (request.Base is null && (request.Head is not null || request.MergeBase))
            throw new ImpactException(ImpactExitCode.CommandLine, "A head or a merge base needs a base.");

        var comparison = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        var baseTree = await ReadBaseTreeAsync(comparison.Base, cancellationToken).ConfigureAwait(false);
        var submodules = await ReadTargetSubmodulesAsync(cancellationToken).ConfigureAwait(false);
        submodules.UnionWith(baseTree.Submodules);

        var changes = await ReadDifferencesAsync(comparison, cancellationToken).ConfigureAwait(false);
        if (comparison.TargetIsWorkingTree)
        {
            foreach (var path in await ReadUntrackedAsync(cancellationToken).ConfigureAwait(false))
            {
                // A file that left the Git index but stays on disk is deleted and untracked at the same time.
                changes[path] = changes.ContainsKey(path) ? ChangeKind.Modified : ChangeKind.Added;
            }
        }

        var files = changes
            .OrderBy(change => change.Key, StringComparer.Ordinal)
            .Select(change => new ChangedFile(change.Key, change.Value, submodules.Contains(change.Key)))
            .ToList();
        return new ChangeSet(comparison, files, baseTree.ProjectFiles);
    }

    /// <summary>The project files on disk: tracked files, and untracked files that Git does not ignore.</summary>
    public async Task<IReadOnlyList<string>> ReadProjectFilesAsync(CancellationToken cancellationToken)
    {
        var tracked = await ReadListAsync(["ls-files", "-z"], cancellationToken).ConfigureAwait(false);
        var untracked = await ReadListAsync(["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken).ConfigureAwait(false);

        return tracked.Concat(untracked)
            .Where(ProjectFile.IsProjectFile)
            .Where(path => File.Exists(RepoPath.ToFull(Root, path)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A value that is different when HEAD, the status or the content of a changed file is different.</summary>
    public async Task<string> ReadFingerprintAsync(ChangeSet changes, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(await ResolveCommitAsync("HEAD", cancellationToken).ConfigureAwait(false)));
        foreach (var entry in await ReadStatusAsync(cancellationToken).ConfigureAwait(false))
            hash.AppendData(Encoding.UTF8.GetBytes(entry + "\0"));

        foreach (var file in changes.Files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Path + "\0"));
            hash.AppendData(await HashFileAsync(RepoPath.ToFull(Root, file.Path), cancellationToken).ConfigureAwait(false));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<byte[]> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [0];
        }
        catch (UnauthorizedAccessException) when (Directory.Exists(path))
        {
            // A submodule is a folder. Its commit is a part of the status.
            return [1];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImpactException(ImpactExitCode.Analysis, $"The changed file '{path}' cannot be read: {ex.Message}", ex);
        }
    }

    private async Task<Comparison> ResolveAsync(ComparisonRequest request, CancellationToken cancellationToken)
    {
        var head = await ResolveCommitAsync("HEAD", cancellationToken).ConfigureAwait(false);
        var target = head;
        if (request.Head is not null)
        {
            target = await ResolveCommitAsync(request.Head, cancellationToken).ConfigureAwait(false);
            if (target != head)
                throw new ImpactException(ImpactExitCode.Prerequisite, $"The working tree is at commit {head}, not at '{request.Head}' ({target}).");
            if ((await ReadStatusAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
                throw new ImpactException(ImpactExitCode.Prerequisite, "The working tree has changes that are not in the commit of the head. Commit or remove them, or compare without a head.");
        }

        var from = await ResolveCommitAsync(request.Base ?? "HEAD", cancellationToken).ConfigureAwait(false);
        if (request.MergeBase)
        {
            var result = await RunAsync(["merge-base", from, target], cancellationToken).ConfigureAwait(false);
            var mergeBase = result.Output.Trim();
            if (!result.Succeeded || mergeBase.Length == 0)
                throw new ImpactException(ImpactExitCode.Prerequisite, $"The commits {from} and {target} have no merge base in this repository. A shallow clone can cause this.");
            from = mergeBase;
        }

        return new Comparison(from, head, request.Head is null, request.MergeBase);
    }

    private async Task<string> ResolveCommitAsync(string revision, CancellationToken cancellationToken)
    {
        var result = await RunAsync(["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"], cancellationToken).ConfigureAwait(false);
        var id = result.Output.Trim();
        if (!result.Succeeded || id.Length == 0)
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The commit '{revision}' does not exist in this repository. The tool does not fetch it.");
        return id;
    }

    private async Task<Dictionary<string, ChangeKind>> ReadDifferencesAsync(Comparison comparison, CancellationToken cancellationToken)
    {
        List<string> arguments =
        [
            "-c", "diff.autoRefreshIndex=true",
            "diff", "--name-status", "--no-renames", "--no-ext-diff", "--no-textconv", "--no-relative",
            "--ignore-submodules=none", "--no-color", "-z", comparison.Base,
        ];
        if (!comparison.TargetIsWorkingTree)
            arguments.Add(comparison.Head);
        arguments.Add("--");

        var fields = await ReadWithIndexCopyAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (fields.Count % 2 != 0)
            throw new ImpactException(ImpactExitCode.Analysis, "The list of changes from Git is not complete.");

        var changes = new Dictionary<string, ChangeKind>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i += 2)
        {
            changes[fields[i + 1]] = fields[i][0] switch
            {
                'A' => ChangeKind.Added,
                'D' => ChangeKind.Deleted,
                'M' or 'T' or 'U' => ChangeKind.Modified,
                _ => throw new ImpactException(ImpactExitCode.Analysis, $"Git gave the unknown change '{fields[i]}'."),
            };
        }

        return changes;
    }

    /// <summary>
    /// "git diff" stores fresh file times in the Git index, also without optional locks. Without that setting it reports
    /// each file with a new time as changed. A copy of the index gives the correct answer and keeps the original.
    /// </summary>
    private async Task<List<string>> ReadWithIndexCopyAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var index = await ReadLineAsync(["rev-parse", "--git-path", "index"], cancellationToken).ConfigureAwait(false);
        var folder = Directory.CreateTempSubdirectory("gm-impact-");
        try
        {
            var copy = Path.Combine(folder.FullName, "index");
            var original = Path.Combine(Root, index);
            if (File.Exists(original))
                File.Copy(original, copy);

            var variables = new Dictionary<string, string?>(Variables) { ["GIT_INDEX_FILE"] = copy };
            return await ReadListAsync(arguments, cancellationToken, variables).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The Git index cannot be copied: {ex.Message}", ex);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private async Task<string> ReadLineAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var lines = await ReadListAsync(arguments, cancellationToken).ConfigureAwait(false);
        return lines.Count == 0 ? "" : lines[0].TrimEnd('\r', '\n');
    }

    private async Task<IEnumerable<string>> ReadUntrackedAsync(CancellationToken cancellationToken) =>
        (await ReadListAsync(["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken).ConfigureAwait(false))
        .Where(path => !path.StartsWith(ProviderFolder, StringComparison.Ordinal));

    internal async Task<IReadOnlyList<string>> ReadStatusAsync(CancellationToken cancellationToken) =>
        (await ReadListAsync(
            ["status", "--porcelain=v1", "--no-renames", "--untracked-files=all", "--ignore-submodules=none", "-z"],
            cancellationToken).ConfigureAwait(false))
        .Where(entry => !entry.StartsWith("?? " + ProviderFolder, StringComparison.Ordinal))
        .ToList();

    private async Task<(HashSet<string> Submodules, IReadOnlyList<string> ProjectFiles)> ReadBaseTreeAsync(string commit, CancellationToken cancellationToken)
    {
        var submodules = new HashSet<string>(StringComparer.Ordinal);
        var projects = new List<string>();
        foreach (var (mode, path) in await ReadModesAsync(["ls-tree", "-r", "-z", "--full-tree", commit], cancellationToken).ConfigureAwait(false))
        {
            if (mode == SubmoduleMode)
                submodules.Add(path);
            else if (ProjectFile.IsProjectFile(path))
                projects.Add(path);
        }

        return (submodules, projects);
    }

    private async Task<HashSet<string>> ReadTargetSubmodulesAsync(CancellationToken cancellationToken) =>
        (await ReadModesAsync(["ls-files", "--stage", "-z"], cancellationToken).ConfigureAwait(false))
        .Where(entry => entry.Mode == SubmoduleMode)
        .Select(entry => entry.Path)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Reads lines of the form "mode ... TAB path", which ls-tree and ls-files share.</summary>
    private async Task<IEnumerable<(string Mode, string Path)>> ReadModesAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        (await ReadListAsync(arguments, cancellationToken).ConfigureAwait(false))
        .Select(entry => (entry[..entry.IndexOf(' ')], entry[(entry.IndexOf('\t') + 1)..]));

    private async Task<List<string>> ReadListAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? variables = null)
    {
        var result = await RunAsync(_gate, Root, arguments, cancellationToken, variables).ConfigureAwait(false);
        if (!result.Succeeded)
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The command 'git {arguments[0]}' failed. {FirstLine(result.Error)}".TrimEnd());
        return [.. result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    internal Task<ProcessResult> CreateBaselineAsync(string path, string commit, CancellationToken token) =>
        RunAsync(["-c", "core.hooksPath=" + Path.Combine(Path.GetTempPath(), "gm-impact-no-hooks"), "worktree", "add", "--detach", path, commit], token);

    internal Task<ProcessResult> RemoveBaselineAsync(string path, CancellationToken token) =>
        RunAsync(["worktree", "remove", "--force", path], token);

    private Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        RunAsync(_gate, Root, arguments, cancellationToken);

    private static async Task<ProcessResult> RunAsync(
        IProcessGate gate,
        string folder,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? variables = null)
    {
        var result = await gate.RunAsync(
            new ProcessRequest("git", arguments, folder) { Timeout = CommandLimit, Environment = variables ?? Variables },
            cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The command 'git {arguments[0]}' reached the time limit of {CommandLimit.TotalSeconds:0} s.");
        return result;
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();
}
