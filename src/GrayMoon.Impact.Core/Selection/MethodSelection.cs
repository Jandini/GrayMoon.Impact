namespace GrayMoon.Impact.Core.Selection;

/// <summary>A provisional, experimental xUnit selection, verified against runner discovery.</summary>
public sealed record MethodSelection(string Filter, IReadOnlyDictionary<string, int> Methods, int DiscoveredMethods)
{
    internal bool RequiresBuild { get; init; }
    internal string? TestAssembly { get; init; }
    internal IReadOnlyList<string> Assemblies { get; init; } = [];
    internal string? OutputFingerprint { get; init; }

    public bool Contains(string? className, string? methodName) =>
        className is not null && methodName is not null && Methods.ContainsKey(GrayMoon.Impact.Core.Indexing.TestIdentity.Normalize(className + "." + methodName));
}
