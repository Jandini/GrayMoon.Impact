using System.Text;
using GrayMoon.Impact.Core.Running;

namespace GrayMoon.Impact.Core.Indexing;

internal static class RecordingReader
{
    internal static RecordedProject Read(string project, string path, string trx, string root,
        IReadOnlyList<RecordingWeaver.Site> sites, TextWriter? provenance = null,
        TextWriter? dependencyTrace = null, string? tracePath = null, string structureSignature = "",
        Dictionary<string, InitializerObservation>? initializers = null)
    {
        if (!File.Exists(path)) throw new InvalidDataException("Collector did not produce a complete recording.");
        using var reader = new StreamReader(path);
        if (reader.ReadLine() != "impact-recording-4") throw new InvalidDataException("Invalid or overlapping test lifecycle.");
        var cases = new Dictionary<string, RecordedCase>(StringComparer.Ordinal);
        var entries = new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal);
        var hits = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var paths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var managedReasons = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var resourceReasons = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var groupUses = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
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
                case "F" or "D" when fields.Length == 3:
                    if (!paths.TryGetValue(test, out var files)) paths[test] = files = new(RepoPath.Comparer);
                    if (RepoPath.FromFull(root, Decode(fields[2])) is { Length: > 0 } relative)
                    {
                        relative = relative.TrimEnd('/');
                        files.Add(fields[0] == "D" ? ResourceDependency.Prefix(relative) : relative);
                    }
                    break;
                case "P" when fields.Length == 4:
                    var suffix = Decode(fields[3]);
                    if (!ResourceDependency.ValidSuffix(suffix))
                        throw new InvalidDataException("Invalid directory search suffix.");
                    if (RepoPath.FromFull(root, Decode(fields[2])) is { } directory)
                    {
                        if (!paths.TryGetValue(test, out var searches)) paths[test] = searches = new(RepoPath.Comparer);
                        searches.Add(ResourceDependency.Search(directory, suffix));
                    }
                    break;
                case "U" or "R" when fields.Length == 3:
                    var reasons = fields[0] == "U" ? managedReasons : resourceReasons;
                    if (!reasons.TryGetValue(test, out var reasonIds)) reasons[test] = reasonIds = [];
                    var reason = int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture);
                    if (reason < 0 || reason >= sites.Count || sites[reason].Operation is null)
                        throw new InvalidDataException("Unknown uncertainty reason.");
                    reasonIds.Add(reason);
                    break;
                case "G" when fields.Length == 3:
                    if (!groupUses.TryGetValue(test, out var used)) groupUses[test] = used = new(StringComparer.Ordinal);
                    var group = Decode(fields[2]);
                    if (!group.StartsWith('@')) throw new InvalidDataException("Invalid group identity.");
                    used.Add(group);
                    break;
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
        var uncertain = managedReasons.Keys.ToHashSet(StringComparer.Ordinal);
        var resourceUncertain = resourceReasons.Keys.ToHashSet(StringComparer.Ordinal);
        var observedScopes = hits.Keys.Concat(paths.Keys).Concat(uncertain).Concat(resourceUncertain)
            .Concat(groupUses.Keys).Concat(groupUses.Values.SelectMany(x => x)).ToHashSet(StringComparer.Ordinal);
        if (observedScopes.Any(key => key != "*" && !key.StartsWith('@') && !identity.ScopeMethods.ContainsKey(key)) ||
            hits.Values.SelectMany(x => x).Any(id => id < 0 || id >= sites.Count))
            throw new InvalidDataException("Unknown scope or probe identity.");

        var recordedGroups = observedScopes.Where(key => key.StartsWith('@')).ToHashSet(StringComparer.Ordinal);
        var evidence = new ScopedRecordingEvidence(hits, paths, uncertain, resourceUncertain, groupUses, sites, recordedGroups);
        var declaredGroups = sites.Where(site => site.Test is not null)
            .ToLookup(site => site.Test!, site => site.Groups ?? [], StringComparer.Ordinal);
        var names = actual.Keys.Order(StringComparer.Ordinal).ToArray();
        var counts = names.Select(name => actual[name]).ToArray();
        var scopes = identity.ScopeMethods.ToLookup(p => p.Value, p => p.Key, StringComparer.Ordinal);
        // Determine ownership before inverting. Unclaimed setup and truly
        // shared work retain conservative project-wide evidence.
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
            claimed.UnionWith(evidence.Reachable(scopes[name], declaredGroups[name].SelectMany(x => x)));
        var sharedScopes = evidence.Reachable(["*"], recordedGroups.Where(group => !claimed.Contains(group)));
        sharedScopes.Add("*");
        var shared = evidence.Collect(sharedScopes);
        var sharedPaths = shared.Paths;
        var sharedUnknown = shared.Unknown;
        var sharedResourceUnknown = shared.ResourceUnknown;
        var trace = provenance is null ? null : new UncertaintyProvenance(provenance, sites, managedReasons,
            resourceReasons, hits, sharedScopes, names.Length);
        var dependencyReasons = dependencyTrace is not null && !string.IsNullOrWhiteSpace(tracePath)
            ? new DependencyProvenance(dependencyTrace, tracePath, sites, hits, paths, sharedScopes, names.Length) : null;
        var builders = new Dictionary<string, PostingBuilder>(RepoPath.Comparer);
        var unknown = new PostingBuilder(names.Length);
        var theories = new PostingBuilder(names.Length);
        var resourceUnknown = new PostingBuilder(names.Length);
        var groupConsumers = new Dictionary<string, PostingBuilder>(StringComparer.Ordinal);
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
            var owned = evidence.Reachable(scopes[name], declaredGroups[name].SelectMany(x => x));
            foreach (var group in owned.Where(key => key.StartsWith('@') && !sharedScopes.Contains(key)))
            {
                if (!groupConsumers.TryGetValue(group, out var builder)) groupConsumers[group] = builder = new PostingBuilder(names.Length);
                builder.Add(id);
            }
            owned.ExceptWith(sharedScopes);
            trace?.Observe(name, owned, identity.Uncertain.Contains(name));
            dependencyReasons?.Observe(name, owned);
            var local = evidence.Collect(owned);
            isUnknown |= local.Unknown;
            foreach (var dependency in local.Paths) Add(dependency);
            if (!sharedResourceUnknown && local.ResourceUnknown) resourceUnknown.Add(id);
            if (!sharedUnknown && isUnknown) unknown.Add(id);
        }
        trace?.Write();
        dependencyReasons?.Write();
        var postings = new Dictionary<string, PostingSet>(builders.Count + sharedPaths.Count, RepoPath.Comparer);
        foreach (var (dependency, builder) in builders)
            postings.Add(dependency, builder.Finish());
        var all = PostingSet.Every(names.Length);
        foreach (var dependency in sharedPaths)
            postings.Add(dependency, all);
        // Persist lexical scope ownership as well as the flattened postings.
        // A later partial run must not treat the selected subset as every consumer.
        var groups = new Dictionary<string, ScopeObservation>(StringComparer.Ordinal);
        foreach (var group in recordedGroups.Append("*"))
        {
            var direct = evidence.Collect([group]);
            var consumers = sharedScopes.Contains(group) ? all : groupConsumers.GetValueOrDefault(group)?.Finish();
            if (consumers is null || consumers.Count == 0) consumers = all;
            groups.Add(group, new(direct.Paths.Order(RepoPath.Comparer).ToArray(), direct.Unknown, direct.ResourceUnknown, consumers));
        }
        var skips = result.Tests.Where(t => t.Status == TestResultStatus.Skipped)
            .GroupBy(t => TestIdentity.Method(t)!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return new RecordedProject(project, names, counts, postings,
            sharedUnknown ? all : unknown.Finish(), theories.Finish(),
            sharedResourceUnknown ? all : resourceUnknown.Finish(),
            sites.SelectMany(site => site.Sources).Distinct(RepoPath.Comparer).Order(RepoPath.Comparer).ToArray(),
            names.Select(name => skips.GetValueOrDefault(name)).ToArray(), groups, structureSignature, initializers);
    }
}
