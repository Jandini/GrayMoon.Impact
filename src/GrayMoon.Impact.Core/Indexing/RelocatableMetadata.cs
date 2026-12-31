using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Canonicalize Roslyn file-local metadata names, not generated
/// code behavior. The compiler emits &lt;file&gt;F&lt;64 hex&gt;__Type.
/// The file stem and type suffix remain significant. A collision within a
/// module prevents selective structural comparison.</summary>
internal static partial class RelocatableMetadata
{
    [GeneratedRegex(@"(<[^\r\n<>]+>F)[0-9A-F]{64}(?=__)", RegexOptions.CultureInvariant)]
    private static partial Regex FileHash();

    // Same length as the original, including when embedded in a serialized
    // custom attribute's type name. Do not modify IL string values this way.
    private static readonly string CanonicalHash = new('0', 64);
    internal static string Symbol(string value) =>
        value.Contains(">F", StringComparison.Ordinal) ? FileHash().Replace(value, match => match.Groups[1].Value + CanonicalHash) : value;

    internal static bool IsFileLocal(TypeDefinition type)
    {
        for (TypeDefinition? current = type; current is not null; current = current.DeclaringType)
            if (FileHash().IsMatch(current.Name)) return true;
        return false;
    }

    internal static byte[] AttributeBlob(byte[] blob)
    {
        // Preserve serialized attribute framing and every other byte. Latin1
        // round trips the raw bytes, including UTF-8 strings and binary data.
        var text = Encoding.Latin1.GetString(blob);
        var normalized = Symbol(text);
        return normalized == text ? blob : Encoding.Latin1.GetBytes(normalized);
    }

    internal static Func<string, string> SourcePaths(string root, TypeDefinition[] types)
    {
        // Only exact source-document paths may be canonicalized. Do not
        // rewrite arbitrary absolute paths, strings containing paths, or
        // external paths. CallerFilePath is the common relocation case.
        var paths = types.SelectMany(t => t.Methods)
            .SelectMany(m => m.DebugInformation.SequencePoints)
            .Select(p => p.Document.Url)
            .Where(Path.IsPathFullyQualified)
            .Distinct(RepoPath.Comparer)
            .Select(p => (Path: p, Relative: RepoPath.FromFull(root, p)))
            .Where(p => p.Relative is not null && File.Exists(p.Path))
            .ToDictionary(p => p.Path, p => "$repository/" + p.Relative, RepoPath.Comparer);
        return literal => paths.GetValueOrDefault(literal, literal);
    }
}
