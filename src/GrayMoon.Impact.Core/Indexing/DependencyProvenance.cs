namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Opt-in explanation of one path's observed posting. Count distinct
/// consuming methods per cause, not raw probe invocations. A shared cause is
/// counted once for every test; overlapping reasons are not additive.</summary>
internal sealed class DependencyProvenance
{
    private readonly record struct Reason(string Category, string Detail, string Mapping);
    private sealed class Count
    {
        internal int Methods;
        internal string? Sample;
    }
    private readonly TextWriter _writer;
    private readonly string _path;
    private readonly Dictionary<int, Reason> _matchingSites = new();
    private readonly Dictionary<string, HashSet<int>> _hits;
    private readonly Dictionary<string, HashSet<string>> _paths;
    private readonly Dictionary<string, HashSet<Reason>> _groupCache = new(StringComparer.Ordinal);
    private readonly Dictionary<Reason, Count> _counts = new();
    private readonly HashSet<Reason> _shared;
    private int _observed;
    private readonly Dictionary<string, int> _mappingCounts = new(StringComparer.Ordinal);
    private int _moduleOnly;

    internal DependencyProvenance(TextWriter writer, string path, IReadOnlyList<RecordingWeaver.Site> sites,
        Dictionary<string, HashSet<int>> hits, Dictionary<string, HashSet<string>> paths,
        IEnumerable<string> sharedScopes, int total)
    {
        _writer = writer;
        _path = path.Replace('\\', '/');
        for (var id = 0; id < sites.Count; id++)
        {
            var site = sites[id];
            if (site.Sources.Contains(_path, RepoPath.Comparer))
                _matchingSites.Add(id, new("managed", site.Caller ?? "(unknown method)", site.Mapping ?? ""));
        }
        _hits = hits;
        _paths = paths;
        _shared = new();
        foreach (var scope in sharedScopes) _shared.UnionWith(Reasons(scope));
        foreach (var reason in _shared) _counts.Add(reason, new Count { Methods = total });
    }

    private HashSet<Reason> Reasons(string scope)
    {
        if (scope.StartsWith('@') && _groupCache.TryGetValue(scope, out var cached)) return cached;
        var reasons = new HashSet<Reason>();
        if (_hits.TryGetValue(scope, out var ids))
            foreach (var id in ids)
                if (_matchingSites.TryGetValue(id, out var reason)) reasons.Add(reason);
        if (_paths.TryGetValue(scope, out var files))
            foreach (var file in files)
                if (RepoPath.Comparer.Equals(file, _path))
                    reasons.Add(new("resource", file, "exact"));
                else if (file.EndsWith('/') && (file == "./" ||
                    _path.Length >= file.Length && RepoPath.Comparer.Equals(_path[..file.Length], file)))
                    reasons.Add(new("resource", file, "directory"));
        if (scope.StartsWith('@')) _groupCache.Add(scope, reasons);
        return reasons;
    }

    internal void Observe(string name, IEnumerable<string> scopes)
    {
        var reasons = new HashSet<Reason>();
        foreach (var scope in scopes) reasons.UnionWith(Reasons(scope));
        var all = new HashSet<Reason>(reasons);
        all.UnionWith(_shared);
        if (all.Count != 0)
        {
            _observed++;
            foreach (var mapping in all.Select(reason => reason.Mapping).Distinct(StringComparer.Ordinal))
                _mappingCounts[mapping] = _mappingCounts.GetValueOrDefault(mapping) + 1;
            if (all.All(reason => reason.Mapping == "module")) _moduleOnly++;
        }
        reasons.ExceptWith(_shared);
        foreach (var reason in reasons)
        {
            if (!_counts.TryGetValue(reason, out var count)) _counts[reason] = count = new();
            count.Methods++;
            count.Sample ??= name;
        }
    }

    internal void Write()
    {
        _writer.WriteLine("category\tmethods\tscope\tmapping\tdetail\tsample");
        _writer.WriteLine($"summary\t{_observed}\tall\t\t{_path}\t");
        _writer.WriteLine($"mapping-summary\t{_moduleOnly}\tall\tmodule-only\t{_path}\t");
        foreach (var (mapping, count) in _mappingCounts.OrderBy(p => p.Key, StringComparer.Ordinal))
            _writer.WriteLine($"mapping-summary\t{count}\tall\t{mapping}\t{_path}\t");
        static string Clean(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        foreach (var (reason, count) in _counts.OrderByDescending(p => p.Value.Methods).ThenBy(p => p.Key.Detail, StringComparer.Ordinal))
            _writer.WriteLine($"{reason.Category}\t{count.Methods}\t{(_shared.Contains(reason) ? "shared" : "local/group")}\t{reason.Mapping}\t{Clean(reason.Detail)}\t{Clean(count.Sample ?? "")}");
    }
}
