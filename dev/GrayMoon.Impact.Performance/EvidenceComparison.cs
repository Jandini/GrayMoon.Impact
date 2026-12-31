using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Git;

// Experimental semantic comparison. Compare names, row multiplicities, source
// inventory, every decoded posting and uncertainty flag, not serialized bytes.
internal static class EvidenceComparison
{
    internal sealed record Difference(bool Exact, int MissingMethods, int ExtraMethods, int RowCountDifferences,
        int MissingSources, int ExtraSources, long MissingDependencyLinks, long ExtraDependencyLinks,
        int MissingManagedUncertainty, int ExtraManagedUncertainty,
        int MissingResourceUncertainty, int ExtraResourceUncertainty, int MissingTheoryFlags, int ExtraTheoryFlags);

    internal static Difference Compare(RecordedProject reference, RecordedProject candidate)
    {
        var expected = reference.Names.ToHashSet(StringComparer.Ordinal);
        var actual = candidate.Names.ToHashSet(StringComparer.Ordinal);
        var missingMethods = expected.Except(actual).Count();
        var extraMethods = actual.Except(expected).Count();
        var counts = candidate.Names.Select((name, i) => (name, count: candidate.Counts[i]))
            .ToDictionary(x => x.name, x => x.count, StringComparer.Ordinal);
        var rowDifferences = reference.Names.Select((name, i) => (name, count: reference.Counts[i]))
            .Count(x => counts.TryGetValue(x.name, out var count) && count != x.count);
        var missingSources = reference.Sources.Except(candidate.Sources, reference.Sources.Comparer).Count();
        var extraSources = candidate.Sources.Except(reference.Sources, candidate.Sources.Comparer).Count();
        (int Missing, int Extra) Flags(PostingSet? a, PostingSet? b)
        {
            var left = a?.Ids(reference.TestCount).Select(id => reference.Names[id]).ToHashSet(StringComparer.Ordinal) ?? [];
            var right = b?.Ids(candidate.TestCount).Select(id => candidate.Names[id]).ToHashSet(StringComparer.Ordinal) ?? [];
            return (left.Count(x => !right.Contains(x)), right.Count(x => !left.Contains(x)));
        }
        long missingLinks = 0, extraLinks = 0;
        foreach (var path in reference.Dependencies.Keys.Union(candidate.Dependencies.Keys, reference.Dependencies.Comparer))
        {
            var d = Flags(reference.Dependencies.GetValueOrDefault(path), candidate.Dependencies.GetValueOrDefault(path));
            missingLinks += d.Missing; extraLinks += d.Extra;
        }
        var managed = Flags(reference.Uncertain, candidate.Uncertain);
        var resources = Flags(reference.ResourceUncertain, candidate.ResourceUncertain);
        var theories = Flags(reference.Theories, candidate.Theories);
        var exact = missingMethods + extraMethods + rowDifferences + missingSources + extraSources + missingLinks + extraLinks
            + managed.Missing + managed.Extra + resources.Missing + resources.Extra + theories.Missing + theories.Extra == 0;
        return new(exact, missingMethods, extraMethods, rowDifferences, missingSources, extraSources, missingLinks, extraLinks,
            managed.Missing, managed.Extra, resources.Missing, resources.Extra, theories.Missing, theories.Extra);
    }

    // Union evidence by semantic method identity. For replacement, discard only
    // refreshed method observations from the first (old) project. Never publish.
    internal static RecordedProject Merge(IReadOnlyList<RecordedProject> inputs, HashSet<string>? replaced = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in inputs)
            for (var i = 0; i < p.TestCount; i++)
            {
                if (counts.TryGetValue(p.Names[i], out var old) && old != p.Counts[i])
                    throw new InvalidDataException("Inconsistent result multiplicity for " + p.Names[i]);
                counts[p.Names[i]] = p.Counts[i];
            }
        var names = counts.Keys.Order(StringComparer.Ordinal).ToArray();
        var ids = names.Select((name, id) => (name, id)).ToDictionary(x => x.name, x => x.id, StringComparer.Ordinal);
        var dependencies = new Dictionary<string, HashSet<int>>(RepoPath.Comparer);
        var uncertainty = new HashSet<int>();
        var resourceUncertainty = new HashSet<int>();
        var theory = new HashSet<int>();
        for (var part = 0; part < inputs.Count; part++)
        {
            var input = inputs[part];
            IEnumerable<int> Map(PostingSet posting) => posting.Ids(input.TestCount)
                .Select(id => input.Names[id])
                .Where(name => part != 0 || replaced is null || !replaced.Contains(name))
                .Select(name => ids[name]);
            foreach (var (path, posting) in input.Dependencies)
            {
                if (!dependencies.TryGetValue(path, out var set)) dependencies[path] = set = [];
                set.UnionWith(Map(posting));
            }
            uncertainty.UnionWith(Map(input.Uncertain));
            resourceUncertainty.UnionWith(Map(input.ResourceUncertain));
            theory.UnionWith(Map(input.Theories));
        }
        PostingSet Encode(HashSet<int> values) => PostingSet.Encode(names.Length, values.Order());
        return new RecordedProject(inputs[0].Project, names, names.Select(name => counts[name]).ToArray(),
            dependencies.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => Encode(p.Value), RepoPath.Comparer),
            Encode(uncertainty), Encode(theory), Encode(resourceUncertainty),
            inputs.SelectMany(p => p.Sources).Distinct(RepoPath.Comparer).ToArray());
    }
}
