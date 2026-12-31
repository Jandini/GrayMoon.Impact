using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Stable metadata identities for scoped static initialization and xUnit fixtures.</summary>
internal sealed class RecordingGroups
{
    private readonly Dictionary<string, string[]> _fixtures;
    private readonly HashSet<string> _fixtureTypes;
    private readonly Dictionary<TypeDefinition, bool> _attributes = new();

    internal RecordingGroups(TypeDefinition[] types, bool isTest, HashSet<string> fixtureTypes)
    {
        _fixtures = isTest ? BuildFixtures(types) : new(StringComparer.Ordinal);
        _fixtureTypes = fixtureTypes;
        if (isTest)
        {
            _fixtureTypes.UnionWith(types.SelectMany(FixtureReferences).Select(Key));
            _fixtureTypes.UnionWith(_fixtures.Values.SelectMany(x => x));
        }
    }

    internal static string Key(TypeReference reference)
    {
        var type = reference.GetElementType();
        var assembly = type.Scope switch
        {
            AssemblyNameReference name => name.Name,
            ModuleDefinition module => module.Assembly.Name.Name,
            _ => Path.GetFileNameWithoutExtension(type.Scope?.Name ?? type.Module.Assembly.Name.Name),
        };
        return "@" + assembly + ":" + RelocatableMetadata.Symbol(type.FullName);
    }

    private static IEnumerable<TypeReference> FixtureReferences(TypeDefinition type) =>
        type.Interfaces.Select(i => i.InterfaceType).OfType<GenericInstanceType>()
            .Where(i => i.ElementType.FullName is "Xunit.IClassFixture`1" or "Xunit.ICollectionFixture`1")
            .SelectMany(i => i.GenericArguments);

    private static string? Collection(TypeDefinition type, string attribute) =>
        type.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == attribute)
            ?.ConstructorArguments.FirstOrDefault().Value switch
        {
            string name => name,
            TypeReference reference => Key(reference),
            _ => null,
        };

    private static Dictionary<string, string[]> BuildFixtures(TypeDefinition[] types)
    {
        var collections = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            if (Collection(type, "Xunit.CollectionDefinitionAttribute") is not { } name) continue;
            if (!collections.TryGetValue(name, out var groups)) collections[name] = groups = new(StringComparer.Ordinal);
            groups.UnionWith(FixtureReferences(type).Select(Key));
        }
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            var groups = new HashSet<string>(StringComparer.Ordinal);
            TypeDefinition? current = type;
            for (var depth = 0; current is not null && depth < 128; depth++)
            {
                groups.UnionWith(FixtureReferences(current).Select(Key));
                if (Collection(current, "Xunit.CollectionAttribute") is { } collection &&
                    collections.TryGetValue(collection, out var fixtures))
                    groups.UnionWith(fixtures);
                if (current.BaseType is null || current.BaseType.FullName == "System.Object") break;
                try { current = current.BaseType.Resolve(); }
                catch (AssemblyResolutionException) { break; }
                catch (ResolutionException) { break; }
            }
            if (groups.Count != 0) result[Key(type)] = groups.ToArray();
        }
        return result;
    }

    internal string? Scope(MethodDefinition method)
    {
        if (method.IsConstructor && method.IsStatic) return Key(method.DeclaringType);
        for (TypeDefinition? owner = method.DeclaringType; owner is not null; owner = owner.DeclaringType)
        {
            if (_fixtureTypes.Contains(Key(owner))) return Key(owner);
            // Attribute constructors/discovery callbacks are executed outside a
            // test case; associate them with tests that declare the attribute.
            if (!_attributes.TryGetValue(owner, out var attribute)) _attributes[owner] = attribute = IsTestAttribute(owner);
            if (attribute) return Key(owner);
        }
        return null;
    }

    private static bool IsTestAttribute(TypeDefinition type)
    {
        TypeReference? current = type.BaseType;
        for (var depth = 0; current is not null && depth < 128; depth++)
        {
            if (current.FullName is "Xunit.FactAttribute" or "Xunit.TheoryAttribute") return true;
            if (current.FullName is "System.Object" or "System.Attribute") return false;
            try { current = current.Resolve()?.BaseType; }
            catch (AssemblyResolutionException) { return false; }
            catch (ResolutionException) { return false; }
        }
        return false;
    }

    internal string[] Uses(MethodDefinition method, bool test, Instruction[] instructions)
    {
        var groups = new HashSet<string>(StringComparer.Ordinal);
        for (TypeDefinition? owner = method.DeclaringType; owner is not null; owner = owner.DeclaringType)
        {
            if (owner.Methods.Any(m => m.IsConstructor && m.IsStatic) || _fixtureTypes.Contains(Key(owner)))
                groups.Add(Key(owner));
            if (test && _fixtures.TryGetValue(Key(owner), out var fixtures)) groups.UnionWith(fixtures);
        }
        if (test)
            foreach (var attribute in method.CustomAttributes)
                groups.Add(Key(attribute.AttributeType));
        // Static fields can trigger initialization without calling a woven
        // method. Collect their owner groups conservatively at method entry.
        foreach (var instruction in instructions)
            if (instruction.OpCode.Code is Code.Ldsfld or Code.Ldsflda or Code.Stsfld &&
                instruction.Operand is FieldReference field)
                groups.Add(Key(field.DeclaringType));
        return groups.ToArray();
    }

    /// <summary>Wrap grouped methods in an outer finally, including exceptional exits.</summary>
    internal static void Wrap(MethodDefinition method, ILProcessor il, Instruction first,
        string group, MethodReference enter, MethodReference exit)
    {
        if (method.ReturnType.IsByReference || method.Body.Instructions.Any(i => i.OpCode.Code is Code.Tail or Code.Jmp))
            throw new InvalidDataException("Unsupported grouped method body: " + method.FullName);
        var body = method.Body;
        var returns = body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToArray();
        var previous = new VariableDefinition(method.Module.TypeSystem.String);
        body.Variables.Add(previous);
        var result = method.ReturnType.MetadataType == MetadataType.Void ? null : new VariableDefinition(method.ReturnType);
        if (result is not null) body.Variables.Add(result);
        body.InitLocals = true;
        il.InsertBefore(first, il.Create(OpCodes.Ldstr, group));
        il.InsertBefore(first, il.Create(OpCodes.Call, enter));
        il.InsertBefore(first, il.Create(OpCodes.Stloc, previous));
        var start = il.Create(OpCodes.Nop);
        il.InsertBefore(first, start);
        var finallyStart = il.Create(OpCodes.Ldloc, previous);
        var end = il.Create(OpCodes.Nop);
        foreach (var ret in returns)
        {
            if (result is null)
            {
                ret.OpCode = OpCodes.Leave;
                ret.Operand = end;
            }
            else
            {
                ret.OpCode = OpCodes.Stloc;
                ret.Operand = result;
                il.InsertAfter(ret, il.Create(OpCodes.Leave, end));
            }
        }
        foreach (var handler in body.ExceptionHandlers)
        {
            handler.TryEnd ??= finallyStart;
            handler.HandlerEnd ??= finallyStart;
        }
        il.Append(finallyStart);
        il.Append(il.Create(OpCodes.Call, exit));
        il.Append(il.Create(OpCodes.Endfinally));
        il.Append(end);
        if (result is not null) il.Append(il.Create(OpCodes.Ldloc, result));
        il.Append(il.Create(OpCodes.Ret));
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = start, TryEnd = finallyStart, HandlerStart = finallyStart, HandlerEnd = end,
        });
    }
}
