using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Relative to the anchor commit, not the last invocation's HEAD.
/// The entire generation and its postings are written in one checksummed file.</summary>
internal sealed record IndexInput(string Path, ChangeKind Kind, string Content);

internal sealed record IndexGeneration(string Id, string TestedHead, string Environment, string Repository, IndexInput[] Inputs)
{
    internal static IndexGeneration Create(string head, IndexEnvironment environment, IndexInput[] inputs) =>
        new(Guid.NewGuid().ToString("N"), head, environment.Identity, environment.Repository, inputs);
}

internal sealed record IndexEnvironment(string Repository, string Identity)
{
    internal static async Task<IndexEnvironment> ReadAsync(IProcessGate gate, GitAdapter git, CancellationToken token)
    {
        var sdk = await gate.RunAsync(DotnetCommand.Create(git.Root, TimeSpan.FromMinutes(2), "--version"), token).ConfigureAwait(false);
        var runtimes = await gate.RunAsync(DotnetCommand.Create(git.Root, TimeSpan.FromMinutes(2), "--list-runtimes"), token).ConfigureAwait(false);
        if (!sdk.Succeeded || !runtimes.Succeeded)
            throw new ImpactException(ImpactExitCode.Prerequisite, "Cannot identify the .NET recording environment.");
        var recorder = Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll");
        if (!File.Exists(recorder))
            throw new ImpactException(ImpactExitCode.Prerequisite, "Managed recording component is missing.");
        var repository = await git.CommonDirectoryAsync(token).ConfigureAwait(false);
        var identity = string.Join("\n", "differential-v12", sdk.Output.Trim(), runtimes.Output.Trim(),
            RecordingCheckpoint.ToolIdentity(recorder), RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(), RuntimeInformation.ProcessArchitecture.ToString());
        return new(repository, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
    }

    internal bool Matches(IndexGeneration? generation) => generation is not null &&
        RepoPath.Comparer.Equals(Repository, generation.Repository) && Identity == generation.Environment;
}

internal sealed record IndexSnapshot(ChangeSet Changes, IndexInput[] Inputs, string Fingerprint, bool Clean)
{
    internal static async Task<IndexSnapshot> ReadAsync(GitAdapter git, string anchor, CancellationToken token)
    {
        var request = new ComparisonRequest(anchor);
        var changes = await git.ReadChangeSetAsync(request, token).ConfigureAwait(false);
        var fingerprint = await git.ReadFingerprintAsync(changes, token).ConfigureAwait(false);
        var inputs = new List<IndexInput>(changes.Files.Count);
        foreach (var file in changes.Files)
        {
            token.ThrowIfCancellationRequested();
            // Submodule and linked/external input contents cannot be represented
            // by the ordinary tracked-file snapshot. Fail closed.
            if (file.IsSubmodule)
                throw new InvalidDataException("Differential recording cannot snapshot changed submodules.");
            var path = RepoPath.ToFull(git.Root, file.Path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (file.Kind == ChangeKind.Deleted)
                hash.AppendData("deleted"u8);
            else
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException("Differential recording cannot snapshot linked or non-file input: " + file.Path);
                hash.AppendData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? attributes.ToString() : File.GetUnixFileMode(path).ToString()));
                await using var stream = File.OpenRead(path);
                hash.AppendData(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            }
            inputs.Add(new(file.Path, file.Kind, Convert.ToHexString(hash.GetHashAndReset())));
        }
        var clean = (await git.ReadStatusAsync(token).ConfigureAwait(false)).Count == 0;
        var current = await git.ReadChangeSetAsync(request, token).ConfigureAwait(false);
        if (current.Comparison != changes.Comparison || !current.Files.SequenceEqual(changes.Files) ||
            await git.ReadFingerprintAsync(current, token).ConfigureAwait(false) != fingerprint)
            throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed while capturing the index generation.");
        return new(changes, inputs.OrderBy(p => p.Path, StringComparer.Ordinal).ToArray(), fingerprint, clean);
    }

    internal bool Same(IndexSnapshot other) => Changes.Comparison == other.Changes.Comparison &&
        Changes.Files.SequenceEqual(other.Changes.Files) && Inputs.SequenceEqual(other.Inputs) &&
        Fingerprint == other.Fingerprint && Clean == other.Clean;

    // A reversion is a change from the recorded dirty generation, even when
    // Git's comparison against the anchor no longer contains that path.
    internal ChangeSet Delta(IndexGeneration generation, bool explicitBase)
    {
        var previous = generation.Inputs.ToDictionary(p => p.Path, RepoPath.Comparer);
        var current = Inputs.ToDictionary(p => p.Path, RepoPath.Comparer);
        var changed = new Dictionary<string, ChangedFile>(RepoPath.Comparer);
        foreach (var input in Inputs)
        {
            if (explicitBase || !previous.TryGetValue(input.Path, out var prior) || prior != input)
                changed[input.Path] = new(input.Path, priorKind(input, previous));
        }
        foreach (var prior in generation.Inputs)
            if (!current.ContainsKey(prior.Path))
                changed[prior.Path] = new(prior.Path, prior.Kind switch
                {
                    ChangeKind.Added => ChangeKind.Deleted,
                    ChangeKind.Deleted => ChangeKind.Added,
                    _ => ChangeKind.Modified,
                });
        return Changes with { Files = changed.Values.OrderBy(p => p.Path, StringComparer.Ordinal).ToArray() };

        static ChangeKind priorKind(IndexInput input, Dictionary<string, IndexInput> previous)
        {
            // Retain structural invalidation for a file that was previously
            // added or deleted relative to the anchor.
            if (previous.TryGetValue(input.Path, out var old) && old.Kind != ChangeKind.Modified)
                return old.Kind == input.Kind ? input.Kind : ChangeKind.Added;
            return input.Kind;
        }
    }
}
