using System.Text;
using GrayMoon.Impact.Core.Running;

namespace GrayMoon.Impact.Core.Indexing;

internal static class RecordingReader
{
    internal static RecordedProject Read(string project, string path, string trx, string root,
        IReadOnlyList<RecordingWeaver.Site> sites)
    {
        if (!File.Exists(path)) throw new InvalidDataException("Collector did not produce a complete recording.");
        using var reader = new StreamReader(path);
        if (reader.ReadLine() != "impact-recording-2") throw new InvalidDataException("Invalid or overlapping test lifecycle.");
        var cases = new Dictionary<string, RecordedCase>(StringComparer.Ordinal);
        var entries = new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal);
        var hits = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var paths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var uncertain = new HashSet<string>(StringComparer.Ordinal);
        static string Decode(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));
        string? line;
        while ((line = reader.ReadLine()) is not null && line != "end")
        {
            var fields = line.Split('\t');
            if (fields.Length < 2) throw new InvalidDataException("Malformed recording.");
            var test = Decode(fields[1]);
            switch (fields[0])
            {
                case "T" when fields.Length == 4:
                    cases.Add(test, new RecordedCase(Decode(fields[3]), int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case "E" when fields.Length == 4:
                    if (!entries.TryGetValue(test, out var invocations)) entries[test] = invocations = new();
                    invocations.Add(int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture),
                        int.Parse(fields[3], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "M" when fields.Length == 3:
                    if (!hits.TryGetValue(test, out var ids)) hits[test] = ids = [];
                    ids.Add(int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "F" when fields.Length == 3:
                    if (!paths.TryGetValue(test, out var files)) paths[test] = files = new(RepoPath.Comparer);
                    if (RepoPath.FromFull(root, Decode(fields[2])) is { Length: > 0 } relative)
                        files.Add(relative.TrimEnd('/'));
                    break;
                case "U" when fields.Length == 2: uncertain.Add(test); break;
                default: throw new InvalidDataException("Malformed recording entry.");
            }
        }
        if (line != "end" || reader.ReadLine() is not null) throw new InvalidDataException("Incomplete recording.");
        var result = ResultFile.Read(trx);
        if (result.RunnerErrors.Count > 0 || result.Tests.Count == 0 ||
            result.Tests.Any(t => t.Status == TestResultStatus.Failed || t.ClassName is null || t.MethodName is null))
            throw new InvalidDataException("Recording requires a complete, passing test run with known identities.");
        var identity = TestIdentityReconciler.Reconcile(cases, entries, result.Tests, sites);
        var actual = identity.Methods;
        if (hits.Keys.Concat(paths.Keys).Concat(uncertain).Any(key => key != "*" && !identity.ScopeMethods.ContainsKey(key)) ||
            hits.Values.SelectMany(x => x).Any(id => id < 0 || id >= sites.Count))
            throw new InvalidDataException("Unknown scope or probe identity.");

        // Assign method IDs once, and append them in order to adaptive postings.
        // Shared fixture and initialization dependencies are never expanded into
        // every method's dependency set. Process one method's cases at a time.
        var names = actual.Keys.Order(StringComparer.Ordinal).ToArray();
        var counts = names.Select(name => actual[name]).ToArray();
        var scopes = identity.ScopeMethods.ToLookup(p => p.Value, p => p.Key, StringComparer.Ordinal);
        var sharedIds = hits.GetValueOrDefault("*") ?? [];
        var sharedPaths = sharedIds.SelectMany(id => sites[id].Sources)
            .Concat(paths.GetValueOrDefault("*") ?? []).ToHashSet(RepoPath.Comparer);
        var sharedUnknown = uncertain.Contains("*") || sharedIds.Any(id => sites[id].Sources.Length == 0);
        var builders = new Dictionary<string, PostingBuilder>(RepoPath.Comparer);
        var unknown = new PostingBuilder(names.Length);
        var theories = new PostingBuilder(names.Length);
        for (var id = 0; id < names.Length; id++)
        {
            var name = names[id];
            var isUnknown = identity.Uncertain.Contains(name);
            if (identity.Theories.Contains(name)) theories.Add(id);
            void Add(string dependency)
            {
                if (sharedPaths.Contains(dependency)) return;
                if (!builders.TryGetValue(dependency, out var builder))
                    builders[dependency] = builder = new PostingBuilder(names.Length);
                builder.Add(id);
            }
            foreach (var scope in scopes[name])
            {
                if (uncertain.Contains(scope)) isUnknown = true;
                if (hits.TryGetValue(scope, out var methodIds))
                    foreach (var methodId in methodIds)
                    {
                        var sources = sites[methodId].Sources;
                        if (sources.Length == 0) isUnknown = true;
                        foreach (var source in sources) Add(source);
                    }
                if (paths.TryGetValue(scope, out var methodPaths))
                    foreach (var source in methodPaths) Add(source);
            }
            if (!sharedUnknown && isUnknown) unknown.Add(id);
        }
        var postings = new Dictionary<string, PostingSet>(builders.Count + sharedPaths.Count, RepoPath.Comparer);
        foreach (var (dependency, builder) in builders)
            postings.Add(dependency, builder.Finish());
        var all = PostingSet.Every(names.Length);
        foreach (var dependency in sharedPaths)
            postings.Add(dependency, all);
        return new RecordedProject(project, names, counts, postings,
            sharedUnknown ? all : unknown.Finish(), theories.Finish());
    }
}
