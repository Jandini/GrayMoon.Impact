using System.Collections;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Merge by stable test identity, not generation-local integer ID.
/// Partial observations add evidence; a complete passing project can remove
/// obsolete edges. Preserve old evidence for skipped methods.</summary>
internal static class DifferentialMerger
{
    internal static RecordedProject Merge(RecordedProject? previous, RecordedProject fresh, bool whole)
    {
        if (previous is null)
        {
            if (!whole) throw new InvalidDataException("A partial recording has no complete baseline.");
            return fresh;
        }
        if (!RepoPath.Comparer.Equals(previous.Project, fresh.Project))
            throw new InvalidDataException("Recording project identity changed.");
        var oldIds = previous.Names.Select((name, id) => (name, id)).ToDictionary(x => x.name, x => x.id, StringComparer.Ordinal);
        var freshIds = fresh.Names.Select((name, id) => (name, id)).ToDictionary(x => x.name, x => x.id, StringComparer.Ordinal);
        for (var i = 0; i < fresh.TestCount; i++)
        {
            if (!oldIds.TryGetValue(fresh.Names[i], out var old))
            {
                if (!whole) throw new InvalidDataException("Unexpected test identity in partial recording.");
                continue;
            }
            if (!whole && fresh.Counts[i] != previous.Counts[old])
                throw new InvalidDataException("Test row multiplicity changed during partial recording.");
            if (fresh.SkippedCounts[i] > previous.SkippedCounts[old])
                throw new InvalidDataException("Previously passing test rows were skipped; previous generation retained.");
        }
        if (whole && fresh.SkippedCounts.All(count => count == 0)) return fresh;
        var names = whole ? fresh.Names : previous.Names;
        var ids = names.Select((name, id) => (name, id)).ToDictionary(x => x.name, x => x.id, StringComparer.Ordinal);
        var counts = names.Select(name => freshIds.TryGetValue(name, out var id) ? fresh.Counts[id] : previous.Counts[oldIds[name]]).ToArray();
        var skipped = names.Select(name => freshIds.TryGetValue(name, out var id) ? fresh.SkippedCounts[id] : previous.SkippedCounts[oldIds[name]]).ToArray();
        var oldMap = previous.Names.Select(name => ids.TryGetValue(name, out var id) && (!whole || skipped[id] > 0) ? id : -1).ToArray();
        var newMap = fresh.Names.Select(name => ids[name]).ToArray();
        var dependencies = new Dictionary<string, BitArray>(RepoPath.Comparer);
        var uncertain = new BitArray(names.Length);
        var resource = new BitArray(names.Length);
        var theories = new BitArray(names.Length);
        static void Map(PostingSet source, int[] map, BitArray target)
        {
            foreach (var old in source.Ids(map.Length))
                if (map[old] >= 0) target[map[old]] = true;
        }
        BitArray Get(string path)
        {
            if (!dependencies.TryGetValue(path, out var bits)) dependencies[path] = bits = new BitArray(names.Length);
            return bits;
        }
        void Add(RecordedProject project, int[] map)
        {
            foreach (var (path, posting) in project.Dependencies) Map(posting, map, Get(path));
            Map(project.Uncertain, map, uncertain);
            Map(project.ResourceUncertain, map, resource);
            Map(project.Theories, map, theories);
        }
        Add(previous, oldMap);
        Add(fresh, newMap);

        // Lexical initialization and fixture scopes can be observed with only
        // some consumers present. Union their evidence and consumer identities
        // before flattening. A newly discovered partial scope has unknown
        // historical consumers, so widen it to the entire project.
        var scopes = new Dictionary<string, ScopeObservation>(StringComparer.Ordinal);
        PostingSet Encode(BitArray bits) => PostingSet.Encode(names.Length,
            Enumerable.Range(0, names.Length).Where(id => bits[id]));
        foreach (var key in previous.Scopes.Keys.Union(fresh.Scopes.Keys, StringComparer.Ordinal))
        {
            var old = previous.Scopes.GetValueOrDefault(key);
            var observed = fresh.Scopes.GetValueOrDefault(key);
            var consumers = new BitArray(names.Length);
            if (old is not null) Map(old.Consumers, oldMap, consumers);
            if (observed is not null) Map(observed.Consumers, newMap, consumers);
            if (!whole && old is null && observed is not null) consumers.SetAll(true);
            if (key == "*") consumers.SetAll(true);
            var encoded = Encode(consumers);
            if (encoded.Count == 0) continue;
            var paths = (old?.Paths ?? []).Concat(observed?.Paths ?? []).Distinct(RepoPath.Comparer).Order(RepoPath.Comparer).ToArray();
            var managedUnknown = old?.ManagedUnknown == true || observed?.ManagedUnknown == true;
            var resourceUnknown = old?.ResourceUnknown == true || observed?.ResourceUnknown == true;
            foreach (var path in paths) Get(path).Or(consumers);
            if (managedUnknown) uncertain.Or(consumers);
            if (resourceUnknown) resource.Or(consumers);
            scopes.Add(key, new(paths, managedUnknown, resourceUnknown, encoded));
        }
        for (var id = 0; id < skipped.Length; id++)
            if (skipped[id] > 0) uncertain[id] = true;
        var postings = dependencies.Select(p => (p.Key, Posting: Encode(p.Value)))
            .Where(p => p.Posting.Count > 0).ToDictionary(p => p.Key, p => p.Posting, RepoPath.Comparer);
        return new RecordedProject(fresh.Project, names, counts, postings, Encode(uncertain), Encode(theories), Encode(resource),
            previous.Sources.Union(fresh.Sources, RepoPath.Comparer).ToArray(), skipped, scopes, fresh.StructureSignature, fresh.Initializers);
    }
}
