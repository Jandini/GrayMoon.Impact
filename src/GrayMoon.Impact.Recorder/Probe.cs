namespace GrayMoon.Impact.Recorder;

/// <summary>Recording-only runtime. A test records distinct probe IDs, not call counts or traces.</summary>
public static class Probe
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<int>> Methods = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Files = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Unknown = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<string?> Context = new();
    private static string? _active;
    private static Guid _activeId;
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
            _shared = false;
            Hit(id);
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
    private static string Scope() =>
        _shared || Context.Value is { } previous && previous != _active ? Shared : _active ?? Shared;

    internal static void Start(Guid id, string name)
    {
        lock (Gate)
        {
            if (_active is not null || _ended || string.IsNullOrWhiteSpace(name)) _invalid = true;
            _shared = false;
            _active = name;
            _activeId = id;
            Context.Value = name;
            Counts[name] = Counts.GetValueOrDefault(name) + 1;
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
            writer.WriteLine(_invalid ? "invalid" : "impact-recording-1");
            foreach (var (name, count) in Counts)
                writer.WriteLine($"T\t{Encode(name)}\t{count}");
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
