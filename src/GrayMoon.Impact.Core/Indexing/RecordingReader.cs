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
        if (reader.ReadLine() != "impact-recording-1") throw new InvalidDataException("Invalid or overlapping test lifecycle.");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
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
                case "T" when fields.Length == 3:
                    counts.Add(test, int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture));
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
        var actual = result.Tests.GroupBy(t => t.ClassName + "." + t.MethodName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var executed = result.Tests.Where(t => t.Status == TestResultStatus.Passed)
            .GroupBy(t => t.ClassName + "." + t.MethodName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var skipped = result.Tests.Where(t => t.Status == TestResultStatus.Skipped)
            .Select(t => t.ClassName + "." + t.MethodName).ToHashSet(StringComparer.Ordinal);
        if (counts.Keys.Any(t => !actual.ContainsKey(t)) || actual.Any(t => !IndexStore.ValidName(t.Key) ||
            counts.GetValueOrDefault(t.Key) < executed.GetValueOrDefault(t.Key) ||
            counts.GetValueOrDefault(t.Key) > t.Value))
            throw new InvalidDataException("Collector case identities did not reconcile with TRX.");

        var testSites = sites.Select((s, id) => (s, id)).Where(x => x.s.Test is not null)
            .ToDictionary(x => x.s.Test!, x => x.id, StringComparer.Ordinal);
        if (testSites.Keys.Any(t => !actual.ContainsKey(t)) || executed.Any(t => !testSites.TryGetValue(t.Key, out var id) ||
            !hits.TryGetValue(t.Key, out var observed) || !observed.Contains(id)))
            throw new InvalidDataException("Test-entry probes did not reconcile with runner identities.");

        if (hits.Keys.Concat(paths.Keys).Concat(uncertain).Any(t => t != "*" && !actual.ContainsKey(t)) ||
            hits.Values.SelectMany(x => x).Any(id => id < 0 || id >= sites.Count))
            throw new InvalidDataException("Unknown scope or probe identity.");
        foreach (var (test, ids) in hits)
            if (test != "*" && ids.Any(id => sites[id].Test is { } other && other != test))
                throw new InvalidDataException("A test-entry probe was observed in the wrong test scope.");

        uncertain.UnionWith(skipped);
        var inverted = new Dictionary<string, HashSet<string>>(RepoPath.Comparer);
        foreach (var name in actual.Keys)
        {
            var ids = hits.GetValueOrDefault(name) ?? [];
            var shared = hits.GetValueOrDefault("*") ?? [];
            var dependencies = ids.Concat(shared).SelectMany(id => sites[id].Sources)
                .Concat(paths.GetValueOrDefault(name) ?? [])
                .Concat(paths.GetValueOrDefault("*") ?? []);
            foreach (var dependency in dependencies)
            {
                if (!inverted.TryGetValue(dependency, out var consumers)) inverted[dependency] = consumers = new(StringComparer.Ordinal);
                consumers.Add(name);
            }
            if (ids.Concat(shared).Any(id => sites[id].Sources.Length == 0)) uncertain.Add(name);
        }
        return new RecordedProject(project, actual,
            inverted.ToDictionary(pair => pair.Key, pair => pair.Value.Order(StringComparer.Ordinal).ToArray(), RepoPath.Comparer),
            uncertain.Contains("*") ? actual.Keys.ToArray() : uncertain.ToArray());
    }
}
