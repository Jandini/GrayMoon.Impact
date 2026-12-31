using System.Collections;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Indexing;

internal static class StructureSelection
{
    /// <summary>Null filter means execute the entire project. Compare the strict
    /// metadata and wiring signature, then add consumers of changed literal data.
    /// No previous dependency evidence is removed by this operation.</summary>
    internal static (MethodSelection? Filter, string? Reason) Widen(
        RecordedProject? old, StructureFingerprint current, MethodSelection requested)
    {
        if (old is null || old.StructureSignature.Length == 0 || current.Signature.Length == 0)
            return (null, "Structural evidence unavailable. " + string.Join("; ", current.Errors.Take(3)));
        if (old.StructureSignature != current.Signature)
            return (null, "Assembly metadata or nonliteral initializer/dynamic wiring changed. " +
                $"Previous signature {old.StructureSignature[..12]}, current {current.Signature[..12]}.");
        var next = current.Initializers;
        if (!old.Initializers.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(next.Keys))
            return (null, "Literal initializer inventory changed.");
        var changed = next.Where(p => old.Initializers[p.Key] != p.Value).ToArray();
        if (changed.Length == 0) return (requested, null);

        var selected = new BitArray(old.TestCount);
        old.Uncertain.UnionInto(selected);
        foreach (var (key, observation) in changed)
        {
            // A newly reachable direct consumer may not be represented by the
            // old runtime graph. In that case retain the full project fallback.
            if (old.Initializers[key].Referenced != observation.Referenced)
                return (null, "Static initializer reference inventory changed: " + key);
            if (old.Scopes.TryGetValue(key, out var scope))
                scope.Consumers.UnionInto(selected);
            else if (observation.Referenced)
                return (null, "No recorded ownership for referenced initializer: " + key);
        }
        var methods = new Dictionary<string, int>(requested.Methods, StringComparer.Ordinal);
        for (var id = 0; id < old.TestCount; id++)
            if (selected[id]) methods.TryAdd(old.Names[id], old.Counts[id]);
        var detail = $"Literal-only static initialization changed in {changed.Length} scope(s); " +
            $"{methods.Count - requested.Methods.Count} additional historical/uncertain consumer(s). " +
            string.Join(", ", changed.Take(5).Select(p => p.Key));
        if (methods.Count == old.TestCount) return (null, detail);
        var theories = new BitArray(old.TestCount);
        old.Theories.UnionInto(theories);
        var filter = string.Join('|', Enumerable.Range(0, old.TestCount).Where(id => methods.ContainsKey(old.Names[id]))
            .Select(id => "FullyQualifiedName" + (old.Counts[id] > 1 || theories[id] ? "~" : "=") + old.Names[id]));
        return (requested with { Filter = filter, Methods = methods }, detail);
    }
}
