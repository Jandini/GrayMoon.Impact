using System.Globalization;
using System.Text.Json;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Provider;

/// <summary>Why the provider cannot remove a class from the plan.</summary>
internal sealed class ProviderException(string reasonCode, string message) : Exception(message)
{
    public string ReasonCode { get; } = reasonCode;
}

/// <param name="FileCount">No path between two files is longer than this number.</param>
internal sealed record ProviderStatus(int FileCount, bool IsCurrent);

/// <summary>Reads the answers of CodeGraph. Each answer that is not complete or not known is a <see cref="ProviderException"/>.</summary>
internal sealed class CodeGraphAdapter(IProcessGate gate, ProviderCommand command, string root)
{
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan SyncLimit = TimeSpan.FromMinutes(10);

    public async Task<string> ReadVersionAsync(CancellationToken cancellationToken)
    {
        var text = (await RunAsync(CommandLimit, null, cancellationToken, "--version").ConfigureAwait(false)).Trim();
        return text == ProviderCommand.SupportedVersion
            ? text
            : throw new ProviderException(ReasonCodes.ProviderVersion, $"No test of this tool covers version '{text}' of CodeGraph. It needs {ProviderCommand.SupportedVersion}.");
    }

    public async Task<ProviderStatus> ReadStatusAsync(CancellationToken cancellationToken)
    {
        using var document = await ReadJsonAsync(null, cancellationToken, "status", "--json").ConfigureAwait(false);
        return Read(document, status =>
        {
            if (!status.GetProperty("initialized").GetBoolean())
                throw new ProviderException(ReasonCodes.IndexNotUsable, "The repository has no provider index. The tool does not create one.");

            var project = status.GetProperty("projectPath").GetString()!;
            if (!RepoPath.Comparer.Equals(Path.GetRelativePath(root, project), ".") || status.GetProperty("worktreeMismatch").ValueKind != JsonValueKind.Null)
                throw new ProviderException(ReasonCodes.IndexNotUsable, $"The provider index belongs to a different folder: {project}");

            var index = status.GetProperty("index");
            if (index.GetProperty("state").GetString() != "complete"
                || status.GetProperty("rebuildInProgress").GetBoolean()
                || index.GetProperty("reindexRecommended").GetBoolean()
                || new[] { "pendingRefs", "filesNeedingReindex", "filesWithParseErrors" }.Any(name => index.GetProperty(name).GetInt32() != 0))
            {
                throw new ProviderException(ReasonCodes.IndexIncomplete, "The provider index is not complete.");
            }

            var large = index.GetProperty("oversizeFiles").EnumerateArray().Select(file => file.GetProperty("path").GetString()!).ToList();
            if (large.Find(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) is { } source)
                throw new ProviderException(ReasonCodes.FileOverLimit, $"The provider did not read this C# file, because it is too large: {source}");
            // The provider lists only the first 50 files.
            if (large.Count < index.GetProperty("filesOverSizeLimit").GetInt32())
                throw new ProviderException(ReasonCodes.FileOverLimit, "The provider did not read a number of files, because they are too large, and does not list all of them.");

            var pending = status.GetProperty("pendingChanges");
            return new ProviderStatus(
                status.GetProperty("fileCount").GetInt32(),
                new[] { "added", "modified", "removed" }.All(name => pending.GetProperty(name).GetInt32() == 0));
        });
    }

    public Task SyncAsync(CancellationToken cancellationToken) => RunAsync(SyncLimit, null, cancellationToken, "sync");

    /// <summary>The files in the folders that depend on the file. The depth is larger than the longest possible path.</summary>
    /// <param name="testFolders">
    /// The search stops at the files in these folders and returns them. Without this, the provider finds a test file by its
    /// name and leaves out each test in a file with a different name.
    /// </param>
    public async Task<IReadOnlyList<string>> ReadAffectedTestsAsync(string file, IReadOnlyList<string> testFolders, ProviderStatus status, CancellationToken cancellationToken)
    {
        var filter = testFolders.Contains("") ? "/**" : testFolders.Count == 1 ? $"/{testFolders[0]}/**" : $"/{{{string.Join(',', testFolders)}}}/**";
        using var document = await ReadJsonAsync(
            file + "\n", cancellationToken, "affected", "--stdin", "--json", "--cross-tier", "--filter", filter, "-d", (status.FileCount + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        return Read(document, answer => (IReadOnlyList<string>)[.. answer.GetProperty("affectedTests").EnumerateArray().Select(test => test.GetString()!.Replace('\\', '/'))]);
    }

    /// <summary>The names of the types in each file below the folder, in the form of <see cref="CSharpType.Name"/>.</summary>
    public async Task<ILookup<string, string>> ReadTypesAsync(string folder, CancellationToken cancellationToken)
    {
        var search = $"{(folder.Length == 0 ? "" : $"path:\"{folder}/\" ")}kind:class kind:struct kind:interface kind:enum";
        using var document = await ReadJsonAsync(null, cancellationToken, "query", search, "--json", "--limit", "1000000").ConfigureAwait(false);
        return Read(document, answer => answer.EnumerateArray()
            .Select(result => result.GetProperty("node"))
            .Select(node => (Path: node.GetProperty("filePath").GetString()!.Replace('\\', '/'), Name: node.GetProperty("qualifiedName").GetString()!))
            .ToLookup(type => type.Path, type => type.Name, RepoPath.Comparer));
    }

    private async Task<JsonDocument> ReadJsonAsync(string? input, CancellationToken cancellationToken, params string[] arguments)
    {
        var text = await RunAsync(CommandLimit, input, cancellationToken, arguments).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new ProviderException(ReasonCodes.ProviderError, $"CodeGraph gave no JSON document for '{arguments[0]}': {ex.Message}");
        }
    }

    private static T Read<T>(JsonDocument document, Func<JsonElement, T> read)
    {
        try
        {
            return read(document.RootElement);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or NullReferenceException)
        {
            throw new ProviderException(ReasonCodes.ProviderError, $"The answer of CodeGraph has a different form: {ex.Message}");
        }
    }

    private async Task<string> RunAsync(TimeSpan limit, string? input, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessResult result;
        try
        {
            result = await gate.RunAsync(command.Create(root, limit, arguments) with { StandardInput = input }, cancellationToken).ConfigureAwait(false);
        }
        catch (ImpactException ex)
        {
            throw new ProviderException(ReasonCodes.ProviderError, ex.Message);
        }

        if (result.TimedOut)
            throw new ProviderException(ReasonCodes.ProviderError, $"CodeGraph reached the time limit of {limit.TotalSeconds:0} s for '{arguments[0]}'.");
        if (!result.Succeeded || !result.OutputComplete)
            throw new ProviderException(ReasonCodes.ProviderError, $"CodeGraph failed for '{arguments[0]}': {result.Error.Trim()}");
        return result.Output;
    }
}
