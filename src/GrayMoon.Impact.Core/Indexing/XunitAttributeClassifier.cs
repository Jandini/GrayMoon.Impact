using Mono.Cecil;

namespace GrayMoon.Impact.Core.Indexing;

internal enum XunitTestKind : byte { None, Fact, Theory }

/// <summary>Find xUnit test attributes through metadata inheritance without loading or executing them.</summary>
internal sealed class XunitAttributeClassifier
{
    private readonly Dictionary<(string Scope, string Name), XunitTestKind> _cache = new();

    internal XunitTestKind Classify(MethodDefinition method)
    {
        var result = XunitTestKind.None;
        foreach (var attribute in method.CustomAttributes)
        {
            var kind = Classify(attribute.AttributeType);
            if (kind == XunitTestKind.Theory) return kind;
            if (kind == XunitTestKind.Fact) result = kind;
        }
        return result;
    }

    private XunitTestKind Classify(TypeReference attribute)
    {
        var key = (attribute.Scope?.ToString() ?? "", attribute.FullName);
        if (_cache.TryGetValue(key, out var result)) return result;
        result = Walk(attribute);
        _cache.Add(key, result);
        return result;
    }

    private static XunitTestKind Walk(TypeReference attribute)
    {
        // A malformed or cyclic metadata chain must not loop forever.
        TypeReference? current = attribute;
        for (var depth = 0; current is not null && depth < 128; depth++)
        {
            switch (current.FullName)
            {
                case "Xunit.TheoryAttribute": return XunitTestKind.Theory;
                case "Xunit.FactAttribute": return XunitTestKind.Fact;
                case "System.Attribute":
                case "System.Object": return XunitTestKind.None;
            }
            try
            {
                current = current.Resolve()?.BaseType;
            }
            catch (AssemblyResolutionException)
            {
                // Unrelated framework attributes may not be resolvable from
                // private output. Missing test-entry evidence still fails
                // reconciliation; no unrecognized passing test can be ignored.
                return XunitTestKind.None;
            }
            catch (ResolutionException)
            {
                return XunitTestKind.None;
            }
        }
        return XunitTestKind.None;
    }
}
