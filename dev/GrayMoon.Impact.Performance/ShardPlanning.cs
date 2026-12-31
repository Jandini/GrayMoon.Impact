using Mono.Cecil;
using GrayMoon.Impact.Core.Indexing;

internal static class ShardPlanning
{
    internal sealed record CollectionGroup(string Name, string[] Classes, double Weight, bool Exclusive);
    internal sealed record Shard(string[] Classes, double Weight);
    internal sealed record Plan(Shard[] Parallel, string[] Exclusive);

    internal static CollectionGroup[] Build(string assembly, InvestigationDiagnostics.ClassTiming[] timings)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(assembly)!);
        using var module = ModuleDefinition.ReadModule(assembly, new ReaderParameters { AssemblyResolver = resolver, InMemory = true });
        var behavior = module.Assembly.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "Xunit.CollectionBehaviorAttribute");
        if (behavior is not null && (behavior.Properties.Any(p => p.Name == "DisableTestParallelization" && p.Argument.Value is true) ||
            behavior.ConstructorArguments.Count > 0 && !(behavior.ConstructorArguments.Count == 1 &&
                behavior.ConstructorArguments[0].Value is int value && value == 1)))
            throw new InvalidDataException("Assembly disables collection parallelism or uses an unsupported collection factory.");
        var runnerSettings = Path.Combine(Path.GetDirectoryName(assembly)!, "xunit.runner.json");
        if (File.Exists(runnerSettings))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(runnerSettings));
            if (doc.RootElement.TryGetProperty("parallelizeTestCollections", out var enabled) && enabled.ValueKind == System.Text.Json.JsonValueKind.False)
                throw new InvalidDataException("Runner configuration disables collection parallelism.");
        }
        static IEnumerable<TypeDefinition> Types(IEnumerable<TypeDefinition> roots)
        {
            foreach (var t in roots)
            {
                yield return t;
                foreach (var nested in Types(t.NestedTypes)) yield return nested;
            }
        }
        var types = Types(module.Types).ToDictionary(t => t.FullName.Replace('/', '+'), StringComparer.Ordinal);
        static string? Collection(TypeDefinition type, string attribute)
        {
            var a = type.CustomAttributes.SingleOrDefault(x => x.AttributeType.FullName == attribute);
            if (a is null) return null;
            return a.ConstructorArguments.FirstOrDefault().Value as string
                ?? throw new InvalidDataException("Unsupported collection identity: " + type.FullName);
        }
        var exclusive = types.Values.Where(t => t.CustomAttributes.Any(a =>
                a.AttributeType.FullName == "Xunit.CollectionDefinitionAttribute" &&
                a.Properties.Any(p => p.Name == "DisableParallelization" && p.Argument.Value is true)))
            .Select(t => Collection(t, "Xunit.CollectionDefinitionAttribute")!).ToHashSet(StringComparer.Ordinal);
        string Key(string cls)
        {
            if (!IndexStore.ValidName(cls) || !types.TryGetValue(cls, out var type))
                throw new InvalidDataException("Unknown or unsupported TRX test class: " + cls);
            for (TypeDefinition? current = type; current is not null;)
            {
                if (Collection(current, "Xunit.CollectionAttribute") is { } collection) return "collection:" + collection;
                if (current.BaseType is null || current.BaseType.FullName == "System.Object") break;
                current = current.BaseType.Resolve() ?? throw new InvalidDataException("Unresolved base test class: " + cls);
            }
            return "class:" + cls;
        }
        return timings.GroupBy(t => Key(t.ClassName), StringComparer.Ordinal)
            .Select(g => new CollectionGroup(g.Key, g.Select(t => t.ClassName).Order(StringComparer.Ordinal).ToArray(),
                g.Sum(t => Math.Max(t.Seconds, t.Rows * .001)),
                g.Key.StartsWith("collection:", StringComparison.Ordinal) && exclusive.Contains(g.Key["collection:".Length..])))
            .ToArray();
    }

    internal static Plan Balance(CollectionGroup[] groups, int maximum)
    {
        var parallel = groups.Where(g => !g.Exclusive).OrderByDescending(g => g.Weight).ThenBy(g => g.Name, StringComparer.Ordinal).ToArray();
        var bins = Enumerable.Range(0, Math.Min(maximum, parallel.Length)).Select(_ => new List<CollectionGroup>()).ToArray();
        foreach (var group in parallel)
            bins.OrderBy(b => b.Sum(g => g.Weight)).First().Add(group);
        return new(bins.Select(b => new Shard(b.SelectMany(g => g.Classes).ToArray(), b.Sum(g => g.Weight))).ToArray(),
            groups.Where(g => g.Exclusive).SelectMany(g => g.Classes).ToArray());
    }

    // xUnit exposes FullyQualifiedName; class prefixes are shorter than a
    // 6,000-method filter. The TRX union must prove no overlap or omissions.
    internal static string Filter(string[] classes) => string.Join('|',
        classes.Select(cls => "FullyQualifiedName~" + cls + "."));
}
