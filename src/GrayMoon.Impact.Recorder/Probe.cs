namespace GrayMoon.Impact.Recorder;

/// <summary>Recording-only runtime. A test records distinct probe IDs, not call counts or traces.</summary>
public static class Probe
{
#if IMPACT_BENCHMARK_NOOP
    // Same woven method signatures, deliberately no evidence. Never publish an index.
    public static void Hit(int id) { }
    public static string? EnterGroup(string group) => null;
    public static void ExitGroup(string? previous) { }
    public static void TestHit(int id) { }
    public static void FileAccess(string? path, int reason) { }
    public static void DirectoryAccess(string? path, int reason) { }
    public static void DirectoryFileSearch(string? path, string? pattern, int reason) { }
    public static void DirectoryNamesSearch(string? path, string? pattern, int reason) { }
    public static void DirectoryEntrySearch(string? path, string? pattern, int reason) { }
    public static void FileStreamAccess(FileStream? stream, int reason) { }
    public static void StreamReaderAccess(StreamReader? reader, int reason) { }
    public static void Uncertain(int reason) { }
    public static void ResourceUncertain(int reason) { }
    internal static void Start(Guid id, string name) { }
    internal static void End(Guid id) { }
    internal static void Complete(string path) { }
#else
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<int>> Methods = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Files = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Dictionary<int, int>> Entries = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<int>> Unknown = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<int>> ResourceUnknown = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Directories = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<(string Path, string Suffix)>> Searches = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Groups = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<string?> Group = new();
    private static readonly AsyncLocal<string?> Context = new();
#if IMPACT_BENCHMARK_DUPLICATE_CACHE
    private static volatile string? _active;
    // A hit is a monotonic membership fact. Cache only facts already inserted
    // under Gate, keyed by the exact scope reference and probe ID.
    [ThreadStatic] private static HitCache? _cache;
    private sealed class HitCache
    {
        internal readonly string?[] Scopes = new string?[256];
        internal readonly int[] Ids = new int[256];
    }
#else
    private static string? _active;
#endif
    private static Guid _activeId;
    private static string? _lastCase;
    private static bool _invalid;
    private static bool _ended;
    private const string Shared = "*";

    // The collector and the probes run in the same testhost. Serialization is
    // intentional; a detected overlapping case invalidates the recording.
    public static void Hit(int id)
    {
#if IMPACT_BENCHMARK_DUPLICATE_CACHE
        // Resolve scope using one volatile active-case snapshot. Cache hits
        // linearize at that observation; a scope mismatch always falls back
        // to the original locked resolution. No entries are speculative.
        var snapshot = _active;
        var scope = Group.Value ?? (Context.Value is { } context
            ? snapshot is null || context == snapshot ? context : Shared
            : snapshot ?? Shared);
        var cache = _cache;
        var slot = id & 255;
        if (cache is not null && cache.Ids[slot] == id && ReferenceEquals(cache.Scopes[slot], scope))
            return;
#endif
        lock (Gate)
        {
            if (_ended) return;
            var key = Scope();
            if (!Methods.TryGetValue(key, out var set)) Methods[key] = set = [];
            set.Add(id);
#if IMPACT_BENCHMARK_DUPLICATE_CACHE
            cache ??= _cache = new HitCache();
            cache.Ids[slot] = id;
            cache.Scopes[slot] = key;
#endif
        }
    }

    // Shared setup is lexical, not a sticky flag. AsyncLocal flows into async
    // continuations; a finally in the woven method restores the caller's scope.
    public static string? EnterGroup(string group)
    {
        lock (Gate)
        {
            var previous = Group.Value;
            if (_ended) return previous;
            var owner = Scope();
            if (owner != Shared && owner != group)
            {
                if (!Groups.TryGetValue(owner, out var used)) Groups[owner] = used = new(StringComparer.Ordinal);
                used.Add(group);
            }
            Group.Value = group;
            return previous;
        }
    }

    public static void ExitGroup(string? previous) => Group.Value = previous;

    public static void TestHit(int id)
    {
        lock (Gate)
        {
            if (_ended) return;
            // Some adapters report one start/end pair for a deferred theory
            // with multiple result rows. Preserve the last case as a candidate
            // when the next woven test entry occurs outside that pair.
            var key = _active ?? _lastCase ?? Shared;
            Context.Value = key;
            if (!Entries.TryGetValue(key, out var entries))
                Entries[key] = entries = new Dictionary<int, int>();
            entries[id] = entries.GetValueOrDefault(id) + 1;
            if (!Methods.TryGetValue(key, out var set)) Methods[key] = set = [];
            set.Add(id);
        }
    }

    public static void FileAccess(string? path, int reason) => RecordPath(path, reason, Files);

    public static void DirectoryAccess(string? path, int reason) => RecordPath(path, reason, Directories);

    // Existing-file content changes cannot alter the set of directory
    // names. Add/delete/rename still cause structural fallback in the planner.
    // Patterns containing path components may escape the declared root.
    private static bool LocalPattern(string? pattern) =>
        !string.IsNullOrEmpty(pattern) && !pattern.Contains('/') && !pattern.Contains('\\') && !pattern.Contains('\0');

    public static void DirectoryNamesSearch(string? path, string? pattern, int reason)
    {
        if (LocalPattern(pattern)) FileAccess(path, reason);
        else ResourceUncertain(reason);
    }

    public static void DirectoryEntrySearch(string? path, string? pattern, int reason)
    {
        if (LocalPattern(pattern)) DirectoryAccess(path, reason);
        else ResourceUncertain(reason);
    }

    public static void DirectoryFileSearch(string? path, string? pattern, int reason)
    {
        if (!LocalPattern(pattern)) { ResourceUncertain(reason); return; }
        // Only simple *.extension searches can be bounded portably.
        // Ignore recursion and case to over-select, never under-select.
        if (pattern!.Length is < 3 or > 34 || !pattern.StartsWith("*.", StringComparison.Ordinal) ||
            !pattern[2..].All(char.IsAsciiLetterOrDigit))
        {
            DirectoryAccess(path, reason);
            return;
        }
        if (path is null) return;
        lock (Gate)
        {
            if (_ended) return;
            var key = Scope();
            try
            {
                var full = Path.GetFullPath(path);
                if (!Searches.TryGetValue(key, out var set)) Searches[key] = set = [];
                set.Add((full, pattern[1..].ToLowerInvariant()));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                AddReason(ResourceUnknown, key, reason);
            }
        }
    }

    // A FileStream opened using a handle may have no usable filename.
    // Subclasses can override I/O and readers may wrap arbitrary streams.
    // Inspect only exact framework types; do not invoke application code.
    public static void FileStreamAccess(FileStream? stream, int reason)
    {
        if (stream is null) return; // original receiver will throw
        if (stream.GetType() != typeof(FileStream)) { ResourceUncertain(reason); return; }
        try
        {
            var name = stream.Name;
            if (Path.IsPathFullyQualified(name)) FileAccess(name, reason);
            else ResourceUncertain(reason);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException or ArgumentException)
        { ResourceUncertain(reason); }
    }

    public static void StreamReaderAccess(StreamReader? reader, int reason)
    {
        if (reader is null) return;
        if (reader.GetType() != typeof(StreamReader)) { ResourceUncertain(reason); return; }
        try
        {
            if (reader.BaseStream is FileStream stream) FileStreamAccess(stream, reason);
            else ResourceUncertain(reason);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException or ArgumentException)
        { ResourceUncertain(reason); }
    }

    private static void RecordPath(string? path, int reason, Dictionary<string, HashSet<string>> destination)
    {
        if (path is null) return;
        lock (Gate)
        {
            if (_ended) return;
            var key = Scope();
            try
            {
                var full = Path.GetFullPath(path);
                if (!destination.TryGetValue(key, out var set)) destination[key] = set = new(StringComparer.Ordinal);
                set.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                AddReason(ResourceUnknown, key, reason);
            }
        }
    }

    public static void Uncertain(int reason)
    {
        lock (Gate)
            if (!_ended) AddReason(Unknown, Scope(), reason);
    }

    public static void ResourceUncertain(int reason)
    {
        lock (Gate)
            if (!_ended) AddReason(ResourceUnknown, Scope(), reason);
    }

    private static void AddReason(Dictionary<string, HashSet<int>> reasons, string scope, int reason)
    {
        if (!reasons.TryGetValue(scope, out var ids)) reasons[scope] = ids = [];
        ids.Add(reason);
    }

    // A stale context that overlaps a different active case is still shared.
    // A continuation after the case ends retains its originating case.
    private static string Scope()
    {
        if (Group.Value is { } group) return group;
        if (Context.Value is { } previous)
            return _active is null || previous == _active ? previous : Shared;
        return _active ?? Shared;
    }

    internal static void Start(Guid id, string name)
    {
        lock (Gate)
        {
            if (_active is not null || _ended || id == Guid.Empty || string.IsNullOrWhiteSpace(name)) _invalid = true;
            var key = id.ToString("D");
            if (Names.TryGetValue(key, out var existing) && existing != name) _invalid = true;
            Names[key] = name;
            _active = key;
            _lastCase = key;
            _activeId = id;
            Context.Value = key;
            Counts[key] = Counts.GetValueOrDefault(key) + 1;
        }
    }

    internal static void End(Guid id)
    {
        lock (Gate)
        {
            if (_active is null || _activeId != id) _invalid = true;
            _active = null;
            Context.Value = null;
        }
    }

    internal static void Complete(string path)
    {
        lock (Gate)
        {
            if (_active is not null) _invalid = true;
            _ended = true;
            // Text protocol is simple, versioned, bounded by distinct dependencies.
            // Base64 encodes names and paths without delimiter ambiguity.
            static string Encode(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s));
            using var writer = new StreamWriter(path + ".tmp");
            writer.WriteLine(_invalid ? "invalid" : "impact-recording-4");
            foreach (var (key, count) in Counts)
                writer.WriteLine($"T\t{Encode(key)}\t{count}\t{Encode(Names[key])}");
            foreach (var (key, entries) in Entries)
                foreach (var (id, count) in entries) writer.WriteLine($"E\t{Encode(key)}\t{id}\t{count}");
            foreach (var (name, ids) in Methods)
                foreach (var id in ids) writer.WriteLine($"M\t{Encode(name)}\t{id}");
            foreach (var (name, files) in Files)
                foreach (var file in files) writer.WriteLine($"F\t{Encode(name)}\t{Encode(file)}");
            foreach (var (name, paths) in Directories)
                foreach (var directory in paths) writer.WriteLine($"D\t{Encode(name)}\t{Encode(directory)}");
            foreach (var (name, searches) in Searches)
                foreach (var (directory, suffix) in searches) writer.WriteLine($"P\t{Encode(name)}\t{Encode(directory)}\t{Encode(suffix)}");
            foreach (var (name, ids) in Unknown)
                foreach (var id in ids) writer.WriteLine($"U\t{Encode(name)}\t{id}");
            foreach (var (name, ids) in ResourceUnknown)
                foreach (var id in ids) writer.WriteLine($"R\t{Encode(name)}\t{id}");
            foreach (var (owner, groups) in Groups)
                foreach (var group in groups) writer.WriteLine($"G\t{Encode(owner)}\t{Encode(group)}");
            writer.WriteLine("end");
            writer.Close();
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
#endif
}
