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

        // Union every case (including separately discovered parameter rows) into
        // its canonical method. Shared fixture and initialization hits apply to all.
        var methodHits = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var methodPaths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var methodUncertain = identity.Uncertain;
        foreach (var (scope, method) in identity.ScopeMethods)
        {
            if (!methodHits.TryGetValue(method, out var methodIds)) methodHits[method] = methodIds = [];
            methodIds.UnionWith(hits.GetValueOrDefault(scope) ?? []);
            if (!methodPaths.TryGetValue(method, out var files)) methodPaths[method] = files = new(RepoPath.Comparer);
            files.UnionWith(paths.GetValueOrDefault(scope) ?? []);
            if (uncertain.Contains(scope)) methodUncertain.Add(method);
        }
        var inverted = new Dictionary<string, HashSet<string>>(RepoPath.Comparer);
        foreach (var name in actual.Keys)
        {
            var ids = methodHits.GetValueOrDefault(name) ?? [];
            var shared = hits.GetValueOrDefault("*") ?? [];
            var dependencies = ids.Concat(shared).SelectMany(id => sites[id].Sources)
                .Concat(methodPaths.GetValueOrDefault(name) ?? [])
                .Concat(paths.GetValueOrDefault("*") ?? []);
            foreach (var dependency in dependencies)
            {
                if (!inverted.TryGetValue(dependency, out var consumers)) inverted[dependency] = consumers = new(StringComparer.Ordinal);
                consumers.Add(name);
            }
            if (ids.Concat(shared).Any(id => sites[id].Sources.Length == 0)) methodUncertain.Add(name);
        }
        return new RecordedProject(project, actual,
            inverted.ToDictionary(pair => pair.Key, pair => pair.Value.Order(StringComparer.Ordinal).ToArray(), RepoPath.Comparer),
            uncertain.Contains("*") ? actual.Keys.ToArray() : methodUncertain.ToArray())
            { Theories = identity.Theories.ToArray() };
    }
}
