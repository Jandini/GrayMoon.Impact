namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Optional diagnostics; not part of the compact index. Counts distinct consuming methods
/// per scope, including the project-wide expansion of genuinely shared evidence.</summary>
internal sealed class UncertaintyProvenance(
    TextWriter writer, IReadOnlyList<RecordingWeaver.Site> sites,
    Dictionary<string, HashSet<int>> managed, Dictionary<string, HashSet<int>> resources,
    Dictionary<string, HashSet<int>> hits, HashSet<string> shared, int total)
{
    private sealed class Consumers
    {
        internal int Count;
        internal List<string> Sample { get; } = [];
        internal void Add(string method)
        {
            Count++;
            if (Sample.Count < 3) Sample.Add(method);
        }
    }

    private readonly Dictionary<string, Consumers> _consumers = new(StringComparer.Ordinal);
    private readonly Consumers _identity = new();

    internal void Observe(string method, IEnumerable<string> scopes, bool identityUncertain)
    {
        if (identityUncertain) _identity.Add(method);
        foreach (var scope in scopes)
        {
            if (!_consumers.TryGetValue(scope, out var consumers)) _consumers[scope] = consumers = new();
            consumers.Add(method);
        }
    }

    internal void Write()
    {
        writer.WriteLine("category\tmethods\tscopeKind\tscope\tcaller\toperation\tmapping\tsource\tsample");
        static string Escape(string? value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        void Row(string category, string scope, int id)
        {
            var site = sites[id];
            var isShared = shared.Contains(scope);
            var consumers = _consumers.GetValueOrDefault(scope);
            var count = isShared ? total : consumers?.Count ?? 0;
            writer.WriteLine(string.Join('\t', category,
                count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                isShared ? "project-wide" : scope.StartsWith('@') ? "group" : "case",
                Escape(scope), Escape(site.Caller), Escape(site.Operation), Escape(site.Mapping),
                Escape(site.Sources.FirstOrDefault()), Escape(consumers is null ? "" : string.Join(';', consumers.Sample))));
        }
        foreach (var (scope, ids) in managed)
            foreach (var id in ids) Row("managed", scope, id);
        foreach (var (scope, ids) in resources)
            foreach (var id in ids) Row("resource", scope, id);
        foreach (var (scope, ids) in hits)
            foreach (var id in ids)
                if (sites[id].Sources.Length == 0 || sites[id].Mapping == "module")
                    Row(sites[id].Sources.Length == 0 ? "unmapped" : "module-fallback", scope, id);
        if (_identity.Count > 0)
            writer.WriteLine($"identity\t{_identity.Count}\tmethod\t\t\tSkipped or inherited identity\t\t\t{string.Join(';', _identity.Sample)}");
    }
}
