using Mono.Cecil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Recognize source-less Roslyn implementation artifacts, not arbitrary
/// CompilerGenerated members (async bodies, closures, auto-properties, etc.).
/// The originating user method is recorded normally; opaque calls within
/// infrastructure are still probed. Unrecognized helpers retain fallback.</summary>
internal static class CompilerInfrastructure
{
    internal static bool IsInfrastructure(MethodDefinition method)
    {
        var type = method.DeclaringType;
        while (type.DeclaringType is { } parent) type = parent;
        if (!type.CustomAttributes.Any(a => a.AttributeType.FullName ==
                "System.Runtime.CompilerServices.CompilerGeneratedAttribute"))
            return false;
        // Anonymous object layout is emitted at its construction site. The
        // synthesized container has no independent editable source; user
        // expressions and any invoked user methods are still probed.
        if (type.IsSealed && type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal))
            return true;
        if (type.Name is "<>z__ReadOnlyArray`1" or "<>z__ReadOnlyList`1" or "<>z__ReadOnlySingleElementList`1")
            return true;
        return type.Name == "<PrivateImplementationDetails>" &&
            method.DeclaringType == type && method.Name is
                "InlineArrayElementRef" or "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" or
                "InlineArrayFirstElementRef" or "InlineArrayFirstElementRefReadOnly" or "InlineArrayElementRefReadOnly" or
                "ComputeStringHash";
    }
}
