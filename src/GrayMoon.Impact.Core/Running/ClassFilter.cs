namespace GrayMoon.Impact.Core.Running;

/// <summary>The VSTest filter for a list of classes.</summary>
internal static class ClassFilter
{
    /// <summary>The dot at the end prevents a match with a class that has a longer name.</summary>
    public static string Create(IReadOnlyList<string> classes) => string.Join('|', classes.Select(name => $"FullyQualifiedName~{name}."));
}
