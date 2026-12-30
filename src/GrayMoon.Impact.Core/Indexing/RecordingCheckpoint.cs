using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Local, separate from the published index. One atomic snapshot after
/// each complete project. No partial or failed project is eligible for resume.</summary>
internal sealed class RecordingCheckpoint : IDisposable
{
    private readonly FileStream _lease;
    private readonly string _path;
    private readonly DependencyIndex _identity;

    internal RecordingCheckpoint(string indexPath, DependencyIndex identity, string fingerprint, string sdk, string toolIdentity)
    {
        _identity = identity;
        Directory.CreateDirectory(Path.GetDirectoryName(indexPath)!);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join("\n", "checkpoint-v1", identity.Commit, fingerprint, sdk, toolIdentity,
                RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
                string.Join("\n", identity.Projects)))));
        _path = indexPath + ".checkpoint-" + key;
        // Lock the checkout/configuration rather than the checkpoint generation.
        // Do not unlink the lock: on Unix another writer could open a new inode.
        _lease = new FileStream(indexPath + ".record.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal IReadOnlyList<RecordedProject> Load()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            var index = CompactIndexCodec.Read(_path);
            if (index.Version != _identity.Version || index.Root != _identity.Root ||
                index.Commit != _identity.Commit || index.Configuration != _identity.Configuration ||
                !index.Projects.SequenceEqual(_identity.Projects, RepoPath.Comparer))
                return [];
            return index.Recordings;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or OverflowException)
        {
            return [];
        }
    }

    internal void Save(IReadOnlyList<RecordedProject> recordings)
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CompactIndexCodec.Write(temp, _identity with { Recordings = recordings.ToArray() });
            var check = CompactIndexCodec.Read(temp);
            if (check.Commit != _identity.Commit || check.Recordings.Length != recordings.Count)
                throw new InvalidDataException("Checkpoint failed read-after-write verification.");
            File.Move(temp, _path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal void Clear() => File.Delete(_path);
    public void Dispose() => _lease.Dispose();

    internal static string ToolIdentity(string recorder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Works for the framework-dependent distribution and native apphost.
        foreach (var path in new[] { recorder, Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Core.dll"),
                     Path.Combine(AppContext.BaseDirectory, "gm-impact.dll"),
                     Path.Combine(AppContext.BaseDirectory, "gm-impact.exe"),
                     Path.Combine(AppContext.BaseDirectory, "gm-impact") }.Where(File.Exists))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            using var stream = File.OpenRead(path);
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
