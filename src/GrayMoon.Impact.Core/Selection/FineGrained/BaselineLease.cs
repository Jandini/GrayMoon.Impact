using System.Security.Cryptography;
using System.Text;

namespace GrayMoon.Impact.Core.Selection.FineGrained;

/// <summary>Reuses the baseline checkout PATH, not its files, so deterministic builds can
/// reuse graph snapshots. A lease prevents concurrent invocations sharing the path.
/// A left-over checkout is never removed by a later invocation.</summary>
internal sealed class BaselineLease : IDisposable
{
    private readonly FileStream? _lock;
    private readonly DirectoryInfo? _temporary;

    private BaselineLease(string path, FileStream? fileLock, DirectoryInfo? temporary)
    {
        Path = path;
        _lock = fileLock;
        _temporary = temporary;
    }

    public string Path { get; }

    internal static BaselineLease Acquire(string root, string? storage = null)
    {
        FileStream? fileLock = null;
        try
        {
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(root))))[..24];
            var parent = System.IO.Path.Combine(storage ?? System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GrayMoon", "Impact", "baseline"), key);
            Directory.CreateDirectory(parent);
            fileLock = new FileStream(System.IO.Path.Combine(parent, "lease"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var path = System.IO.Path.Combine(parent, "tree");
            if (!Directory.Exists(path) && !File.Exists(path))
                return new BaselineLease(path, fileLock, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

        fileLock?.Dispose();
        var temp = Directory.CreateTempSubdirectory("gm-impact-base-");
        return new BaselineLease(System.IO.Path.Combine(temp.FullName, "tree"), null, temp);
    }

    public void Dispose()
    {
        try
        {
            // The caller removes the worktree with Git. Never delete a leftover tree here.
            if (_temporary is not null && !Directory.Exists(Path) && !File.Exists(Path))
                _temporary.Delete(recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            _lock?.Dispose();
        }
    }
}
