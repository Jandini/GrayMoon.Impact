using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrayMoon.Impact.Core.Selection.FineGrained;

/// <summary>Best-effort, content-addressed cache. No checkout changes, no timestamps as proof.
/// The key includes every output file, scanner version, scope, and the local checkout identity.</summary>
internal sealed class SnapshotCache(string root, string? directory = null)
{
    private const int Schema = 1;
    private const long MaxEntryBytes = 64L * 1024 * 1024;
    private const long MaxCacheBytes = 256L * 1024 * 1024;
    private readonly string _directory = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GrayMoon", "Impact", "snapshots", Digest(Path.GetFullPath(root)));
    private bool _pruned;

    internal sealed record Envelope(int Version, string Key, string PayloadHash, string Payload);

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static string Key(string testAssembly, IReadOnlyList<string> assemblies, CancellationToken token)
    {
        var folder = Path.GetDirectoryName(testAssembly)!;
        var text = new StringBuilder().Append(Schema).Append('|')
            .Append(typeof(SnapshotCache).Assembly.ManifestModule.ModuleVersionId).Append('\n')
            .Append(Path.GetFileName(testAssembly)).Append('\n');
        foreach (var path in assemblies.Select(p => RepoPath.FromFull(folder, p) ??
            throw new InvalidDataException("Assembly is outside its output directory.")).Order(StringComparer.Ordinal))
            text.Append(path.Length).Append(':').Append(path).Append('\n');
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var path = RepoPath.FromFull(folder, file)!;
            text.Append(path.Length).Append(':').Append(path).Append(':').Append(AssemblyImpact.FileHash(file)).Append('\n');
        }
        return Digest(text.ToString());
    }

    internal AssemblyImpact.Snapshot Read(string testAssembly, IReadOnlyList<string> assemblies,
        CancellationToken token, out bool hit, string? checkoutRoot = null)
    {
        var artifactKey = Key(testAssembly, assemblies, token);
        var key = Digest(artifactKey + "|" + checkoutRoot);
        var cached = TryRead(key);
        if (cached is not null && artifactKey == Key(testAssembly, assemblies, token))
        {
            hit = true;
            return cached;
        }
        hit = false;
        var snapshot = AssemblyImpact.Read(testAssembly, assemblies, token, checkoutRoot);
        if (artifactKey != Key(testAssembly, assemblies, token))
            throw new InvalidDataException("Build outputs changed during graph analysis.");
        TryWrite(key, snapshot);
        return snapshot;
    }

    internal AssemblyImpact.Snapshot? TryRead(string key)
    {
        try
        {
            var path = EntryPath(key);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxEntryBytes) return null;
            using var stream = file.OpenRead();
            var envelope = JsonSerializer.Deserialize(stream, SnapshotJsonContext.Default.Envelope);
            if (envelope is null || envelope.Version != Schema || envelope.Key != key ||
                Digest(envelope.Payload) != envelope.PayloadHash) return null;
            var graph = JsonSerializer.Deserialize(envelope.Payload, SnapshotJsonContext.Default.Snapshot);
            if (graph is null || graph.Bodies is null || graph.Shapes is null || graph.Reverse is null ||
                graph.Tests is null || graph.Uncertain is null || graph.OtherFiles is null ||
                graph.Tests.Count == 0 || graph.Tests.Values.Any(test => test is null || !graph.Bodies.ContainsKey(test.Key)))
                return null;
            return graph;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    internal void TryWrite(string key, AssemblyImpact.Snapshot snapshot)
    {
        string? temp = null;
        try
        {
            Directory.CreateDirectory(_directory);
            if (!_pruned) { _pruned = true; Prune(); }
            var payload = JsonSerializer.Serialize(snapshot, SnapshotJsonContext.Default.Snapshot);
            if (Encoding.UTF8.GetByteCount(payload) > MaxEntryBytes / 2) return;
            var envelope = new Envelope(Schema, key, Digest(payload), payload);
            temp = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, envelope, SnapshotJsonContext.Default.Envelope);
            if (new FileInfo(temp).Length <= MaxEntryBytes)
                File.Move(temp, EntryPath(key), overwrite: true);
            Prune();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) { }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private string EntryPath(string key)
    {
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid graph cache key.");
        return Path.Combine(_directory, key + ".json");
    }

    private void Prune()
    {
        long retained = 0;
        foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14) || retained + file.Length > MaxCacheBytes)
                file.Delete();
            else retained += file.Length;
        }
    }
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SnapshotCache.Envelope))]
[JsonSerializable(typeof(AssemblyImpact.Snapshot))]
internal sealed partial class SnapshotJsonContext : JsonSerializerContext;
