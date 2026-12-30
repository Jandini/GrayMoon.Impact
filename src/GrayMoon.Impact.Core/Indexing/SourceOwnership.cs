using Mono.Cecil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Resolve portable PDB documents before weaving. In async/iterator
/// code the source belongs to the kickoff method even when only MoveNext
/// has sequence points. Use nested type evidence before module fallback.</summary>
internal sealed class SourceOwnership
{
    private readonly Dictionary<MethodDefinition, string[]> _direct = new();
    private readonly Dictionary<MethodDefinition, string[]> _stateMachine = new();
    private readonly Dictionary<TypeDefinition, string[]> _typePaths;
    private readonly string[] _module;

    internal SourceOwnership(string root, TypeDefinition[] types)
    {
        var byName = types.ToDictionary(t => t.FullName, StringComparer.Ordinal);
        var typeDocuments = new Dictionary<TypeDefinition, HashSet<string>>();
        foreach (var type in types)
        {
            var documents = new HashSet<string>(RepoPath.Comparer);
            typeDocuments.Add(type, documents);
            foreach (var method in type.Methods)
            {
                var direct = method.DebugInformation.SequencePoints
                    .Select(point => point.Document.Url)
                    .Where(Path.IsPathFullyQualified)
                    .Select(path => RepoPath.FromFull(root, path))
                    .OfType<string>().Distinct(RepoPath.Comparer).ToArray();
                _direct.Add(method, direct);
                documents.UnionWith(direct);
            }
        }

        // The input is a preorder traversal, but depth ordering also makes
        // this independent of the caller's enumeration order.
        static int Depth(TypeDefinition type)
        {
            var depth = 0;
            for (var parent = type.DeclaringType; parent is not null; parent = parent.DeclaringType) depth++;
            return depth;
        }
        foreach (var type in types.OrderByDescending(Depth))
            if (type.DeclaringType is { } parent && typeDocuments.TryGetValue(parent, out var parentDocuments))
                parentDocuments.UnionWith(typeDocuments[type]);

        foreach (var type in types)
            foreach (var method in type.Methods)
            {
                if (!method.HasCustomAttributes) continue;
                var documents = new HashSet<string>(RepoPath.Comparer);
                foreach (var attribute in method.CustomAttributes)
                {
                    if (attribute.AttributeType.FullName is not
                        ("System.Runtime.CompilerServices.AsyncStateMachineAttribute" or
                         "System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
                         "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute") ||
                        attribute.ConstructorArguments.Count != 1 ||
                        attribute.ConstructorArguments[0].Value is not TypeReference reference)
                        continue;

                    var element = reference.GetElementType();
                    // The compiler's generated state machine is in this
                    // module. Do not resolve arbitrary external assemblies.
                    var localReference = element.Scope is ModuleDefinition local && local == type.Module ||
                        element.Scope is AssemblyNameReference assembly && assembly.FullName == type.Module.Assembly.Name.FullName;
                    if (localReference && byName.TryGetValue(element.FullName, out var machine))
                        documents.UnionWith(typeDocuments[machine]);
                }
                if (documents.Count == 0) continue;
                documents.UnionWith(_direct[method]);
                _stateMachine.Add(method, documents.ToArray());
                typeDocuments[type].UnionWith(documents);
            }

        _typePaths = typeDocuments.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        _module = _typePaths.Values.SelectMany(x => x).Distinct(RepoPath.Comparer).ToArray();
    }

    internal (string[] Paths, string Mapping) For(MethodDefinition method)
    {
        if (_stateMachine.TryGetValue(method, out var machine)) return (machine, "state-machine");
        if (_direct[method] is { Length: > 0 } direct) return (direct, "direct");
        for (var owner = method.DeclaringType; owner is not null; owner = owner.DeclaringType)
            if (_typePaths.TryGetValue(owner, out var documents) && documents.Length != 0)
                return (documents, "type");

        // Unrecognized source-less methods remain conservative. They are not
        // silently treated as independent of all user code.
        return (_module, _module.Length == 0 ? "unmapped" : "module");
    }
}
