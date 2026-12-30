namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Resolve lexical setup scopes into the cases that consume them.
/// Cycles and nested initialization are handled by the visited set.</summary>
internal sealed class ScopedRecordingEvidence(
    Dictionary<string, HashSet<int>> hits,
    Dictionary<string, HashSet<string>> paths,
    HashSet<string> uncertain,
    HashSet<string> resourceUncertain,
    Dictionary<string, HashSet<string>> groupUses,
    IReadOnlyList<RecordingWeaver.Site> sites,
    HashSet<string> recordedGroups)
{
    internal sealed record Evidence(HashSet<string> Paths, bool Unknown, bool ResourceUnknown);

    // Cache only group evidence/edges. Case scopes are traversed and discarded
    // one method at a time, so a large theory does not duplicate the index.
    private readonly Dictionary<string, Evidence> _groupEvidence = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _groupEdges = new(StringComparer.Ordinal);

    internal HashSet<string> Reachable(IEnumerable<string> scopes, IEnumerable<string> declared)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (var scope in scopes) pending.Push(scope);
        foreach (var group in declared)
            if (recordedGroups.Contains(group)) pending.Push(group);
        while (pending.TryPop(out var scope))
        {
            if (!visited.Add(scope)) continue;
            foreach (var group in Edges(scope)) pending.Push(group);
        }
        return visited;
    }

    private IEnumerable<string> Edges(string scope)
    {
        if (scope.StartsWith('@') && _groupEdges.TryGetValue(scope, out var cached)) return cached;
        var groups = new HashSet<string>(StringComparer.Ordinal);
        if (groupUses.TryGetValue(scope, out var explicitUses)) groups.UnionWith(explicitUses);
        if (hits.TryGetValue(scope, out var ids))
            foreach (var id in ids)
                if (sites[id].Groups is { } uses)
                    foreach (var group in uses)
                        if (recordedGroups.Contains(group)) groups.Add(group);
        if (scope.StartsWith('@')) _groupEdges[scope] = groups.ToArray();
        return groups;
    }

    internal Evidence Collect(IEnumerable<string> scopes)
    {
        var files = new HashSet<string>(RepoPath.Comparer);
        var unknown = false;
        var resource = false;
        foreach (var scope in scopes)
        {
            var evidence = ScopeEvidence(scope);
            files.UnionWith(evidence.Paths);
            unknown |= evidence.Unknown;
            resource |= evidence.ResourceUnknown;
        }
        return new(files, unknown, resource);
    }

    private Evidence ScopeEvidence(string scope)
    {
        if (scope.StartsWith('@') && _groupEvidence.TryGetValue(scope, out var cached)) return cached;
        var files = new HashSet<string>(RepoPath.Comparer);
        var unknown = uncertain.Contains(scope);
        if (paths.TryGetValue(scope, out var observed)) files.UnionWith(observed);
        if (hits.TryGetValue(scope, out var ids))
            foreach (var id in ids)
            {
                var sources = sites[id].Sources;
                if (sources.Length == 0) unknown = true;
                files.UnionWith(sources);
            }
        var result = new Evidence(files, unknown, resourceUncertain.Contains(scope));
        if (scope.StartsWith('@')) _groupEvidence.Add(scope, result);
        return result;
    }
}
