namespace GrayMoon.Impact.Recorder;

/// <summary>Recording-only runtime. A test records distinct probe IDs, not call counts or traces.</summary>
public static class Probe
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<int>> Methods = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Files = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Dictionary<int, int>> Entries = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Unknown = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<string?> Context = new();
    private static string? _active;
    private static Guid _activeId;
    private static string? _lastCase;
    private static bool _shared;
    private static bool _invalid;
    private static bool _ended;
    private const string Shared = "*";

    // The collector and the probes run in the same testhost. Serialization is
    // intentional; a detected overlapping case invalidates the recording.
    public static void Hit(int id)
    {
        lock (Gate)
        {
            if (_ended) return;
            var key = Scope();
            if (!Methods.TryGetValue(key, out var set)) Methods[key] = set = [];
            set.Add(id);
        }
    }

    // Fixture work (including its transitive calls) is project-wide evidence.
    // Remain shared until a known test entry or the next case starts.
    public static void SharedHit(int id)
    {
        lock (Gate)
        {
            if (_ended) return;
            _shared = true;
            if (!Methods.TryGetValue(Shared, out var set)) Methods[Shared] = set = [];
            set.Add(id);
        }
    }

    public static void TestHit(int id)
    {
        lock (Gate)
        {
            if (_ended) return;
            // Some adapters report one start/end pair for a deferred theory
            // with multiple result rows. Preserve the last case as a candidate
            // when the next woven test entry occurs outside that pair.
            var key = _active ?? _lastCase ?? Shared;
            _shared = false;
            Context.Value = key;
            if (!Entries.TryGetValue(key, out var entries))
                Entries[key] = entries = new Dictionary<int, int>();
            entries[id] = entries.GetValueOrDefault(id) + 1;
            if (!Methods.TryGetValue(key, out var set)) Methods[key] = set = [];
            set.Add(id);
        }
    }

    public static void FileAccess(string? path)
    {
        if (path is null) return;
        lock (Gate)
        {
            if (_ended) return;
            var key = Scope();
            try
            {
                var full = Path.GetFullPath(path);
                if (!Files.TryGetValue(key, out var set)) Files[key] = set = new(StringComparer.Ordinal);
                set.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                Unknown.Add(key);
            }
        }
    }

    public static void Uncertain()
    {
        lock (Gate)
            if (!_ended) Unknown.Add(Scope());
    }

    // Context on a worker thread is not necessarily inherited from VSTest's callback.
    // An observed old context is shared; a missing context uses the serial active case.
    private static string Scope()
    {
        if (_shared) return Shared;
        if (Context.Value is { } previous)
            return previous == _active || _active is null && previous == _lastCase ? previous : Shared;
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
            _shared = false;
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
            _shared = true;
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
            writer.WriteLine(_invalid ? "invalid" : "impact-recording-2");
            foreach (var (key, count) in Counts)
                writer.WriteLine($"T\t{Encode(key)}\t{count}\t{Encode(Names[key])}");
            foreach (var (key, entries) in Entries)
                foreach (var (id, count) in entries) writer.WriteLine($"E\t{Encode(key)}\t{id}\t{count}");
            foreach (var (name, ids) in Methods)
                foreach (var id in ids) writer.WriteLine($"M\t{Encode(name)}\t{id}");
            foreach (var (name, files) in Files)
                foreach (var file in files) writer.WriteLine($"F\t{Encode(name)}\t{Encode(file)}");
            foreach (var name in Unknown) writer.WriteLine($"U\t{Encode(name)}");
            writer.WriteLine("end");
            writer.Close();
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
}
