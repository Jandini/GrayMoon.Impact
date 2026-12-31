using System.Security.Cryptography;
using System.Text;
using GrayMoon.Impact.Core.Selection.FineGrained;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Weaves only private output copies; never writes the developer's original DLLs.</summary>
internal sealed class RecordingWeaver(string root, string recorder)
{
    internal sealed record Site(string[] Sources, string? Test, bool IsTheory = false, string[]? Groups = null,
        string? Caller = null, string? Operation = null, string? Mapping = null);
    internal List<Site> Sites { get; } = [];
    private readonly HashSet<string> _fixtureTypes = new(StringComparer.Ordinal);
    private readonly List<string> _structuralEvidence = [];
    private bool _structureUnsupported;
    internal string StructureSignature => _structureUnsupported ? "" : Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("\n", _structuralEvidence.Order(StringComparer.Ordinal)))));

    private void ObserveStructure(ModuleDefinition module, TypeDefinition[] types)
    {
        try
        {
            var assembly = module.Assembly.Name.Name;
            foreach (var type in types)
            {
                _structuralEvidence.Add(assembly + "!" + type.FullName + "=" + AssemblyImpact.ShapeHash(type));
                foreach (var method in type.Methods.Where(m => m.HasBody))
                {
                    // Method declarations, initializer bodies and recognized dynamic
                    // wiring are conservative invalidation boundaries. Ordinary
                    // leaf method body changes retain the runtime selection.
                    if (method.IsConstructor && method.IsStatic || method.Body.Instructions.Any(i =>
                        i.Operand is MethodReference call && IsDynamicWiring(call)))
                        _structuralEvidence.Add(assembly + "!" + method.FullName + "=" + AssemblyImpact.BodyHash(method));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or AssemblyResolutionException)
        { _structureUnsupported = true; }
    }

    private static bool IsDynamicWiring(MethodReference call)
    {
        var type = call.DeclaringType.FullName;
        return type.StartsWith("Microsoft.Extensions.DependencyInjection.", StringComparison.Ordinal) ||
            type == "System.Activator" || type == "System.IServiceProvider" ||
            type.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) ||
            type == "System.Reflection.Assembly" && call.Name.StartsWith("Load", StringComparison.Ordinal);
    }

    internal void Weave(string path, bool isTest)
    {
        // Resolve attribute bases in the copied target output, not the Impact
        // process's load context. Dispose the resolver to release dependency DLLs.
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
        // TPA paths are available for framework-dependent hosts without using
        // Assembly.Location, which is unsupported for bundled assemblies.
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string platformAssemblies)
        {
            var directories = platformAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(Path.GetDirectoryName).OfType<string>().Distinct(RepoPath.Comparer);
            foreach (var directory in directories) resolver.AddSearchDirectory(directory);
        }
        using var runtime = ModuleDefinition.ReadModule(recorder);
        var probe = runtime.Types.Single(t => t.FullName == "GrayMoon.Impact.Recorder.Probe");
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters
        {
            AssemblyResolver = resolver, ReadSymbols = true, InMemory = true,
            SymbolReaderProvider = new PortablePdbReaderProvider(),
        });
        if (module.Assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
            throw new InvalidDataException("Signed assemblies are not supported by recording.");
        var hit = module.ImportReference(probe.Methods.Single(m => m.Name == "Hit"));
        var enterGroup = module.ImportReference(probe.Methods.Single(m => m.Name == "EnterGroup"));
        var exitGroup = module.ImportReference(probe.Methods.Single(m => m.Name == "ExitGroup"));
        var testHit = module.ImportReference(probe.Methods.Single(m => m.Name == "TestHit"));
        var access = module.ImportReference(probe.Methods.Single(m => m.Name == "FileAccess"));
        var directoryAccess = module.ImportReference(probe.Methods.Single(m => m.Name == "DirectoryAccess"));
        var uncertain = module.ImportReference(probe.Methods.Single(m => m.Name == "Uncertain"));
        var resourceUnknown = module.ImportReference(probe.Methods.Single(m => m.Name == "ResourceUncertain"));
        var types = Types(module.Types).ToArray();
        ObserveStructure(module, types);
        var testAttributes = new XunitAttributeClassifier();
        var groups = new RecordingGroups(types, isTest, _fixtureTypes);
        var ownership = new SourceOwnership(root, types);
        foreach (var type in types)
        {
            foreach (var method in type.Methods.Where(m => m.HasBody && m.Body.Instructions.Count > 0))
            {
                var (sources, mapping) = ownership.For(method);
                var infrastructure = mapping is "module" or "unmapped" && CompilerInfrastructure.IsInfrastructure(method);
                if (infrastructure) { sources = []; mapping = "compiler-infrastructure"; }
                var kind = isTest ? testAttributes.Classify(method) : XunitTestKind.None;
                var test = kind != XunitTestKind.None
                    ? type.FullName.Replace('/', '+') + "." + method.Name : null;
                var id = Sites.Count;
                var il = method.Body.GetILProcessor();
                var original = method.Body.Instructions.ToArray();
                var entry = original[0];
                if (!infrastructure || test is not null)
                {
                    Sites.Add(new Site(sources, test, kind == XunitTestKind.Theory, groups.Uses(method, test is not null, original),
                        method.FullName, Mapping: mapping));
                    entry = il.Create(OpCodes.Ldc_I4, id);
                    il.InsertBefore(original[0], entry);
                    il.InsertBefore(original[0], il.Create(OpCodes.Call, test is not null ? testHit : hit));
                }

                // Preserve branch and EH targets by replacing the original call instruction
                // in place; only one-string static call signatures can be duplicated safely.
                foreach (var instruction in original)
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj) ||
                        instruction.Operand is not MethodReference target) continue;
                    var kindOfCall = RecordingOperation.Classify(target, instruction.OpCode.Code);
                    if (kindOfCall == RecordingOperation.Kind.None) continue;
                    if (instruction.Previous?.OpCode.OpCodeType == OpCodeType.Prefix)
                        throw new InvalidDataException("Unsupported prefixed resource call.");
                    var reason = Sites.Count;
                    Sites.Add(new Site(sources, null, Caller: method.FullName,
                        Operation: target.FullName, Mapping: mapping));
                    if (kindOfCall is RecordingOperation.Kind.FilePath or RecordingOperation.Kind.DirectoryPath)
                    {
                        RecordingOperation.WeavePath(method, il, instruction, target, reason,
                            kindOfCall == RecordingOperation.Kind.FilePath ? access : directoryAccess);
                    }
                    else
                    {
                        var call = il.Create(instruction.OpCode, target);
                        instruction.OpCode = OpCodes.Ldc_I4;
                        instruction.Operand = reason;
                        var marker = il.Create(OpCodes.Call, kindOfCall == RecordingOperation.Kind.ResourceUnknown
                            ? resourceUnknown : uncertain);
                        il.InsertAfter(instruction, marker);
                        il.InsertAfter(marker, call);
                    }
                }
                if (!infrastructure && groups.Scope(method) is { } group)
                    RecordingGroups.Wrap(method, il, entry, group, enterGroup, exitGroup);
                // Inserting IL can invalidate short branch displacements.
                foreach (var instruction in method.Body.Instructions)
                    instruction.OpCode = LongBranch(instruction.OpCode);
                method.Body.MaxStackSize = Math.Max(method.Body.MaxStackSize + 2, 4);
            }
        }
        module.Write(path, new WriterParameters { WriteSymbols = true, SymbolWriterProvider = new PortablePdbWriterProvider() });
    }

    private static OpCode LongBranch(OpCode code) => code.Code switch
    {
        Code.Br_S => OpCodes.Br, Code.Brfalse_S => OpCodes.Brfalse, Code.Brtrue_S => OpCodes.Brtrue,
        Code.Beq_S => OpCodes.Beq, Code.Bge_S => OpCodes.Bge, Code.Bgt_S => OpCodes.Bgt,
        Code.Ble_S => OpCodes.Ble, Code.Blt_S => OpCodes.Blt, Code.Bne_Un_S => OpCodes.Bne_Un,
        Code.Bge_Un_S => OpCodes.Bge_Un, Code.Bgt_Un_S => OpCodes.Bgt_Un,
        Code.Ble_Un_S => OpCodes.Ble_Un, Code.Blt_Un_S => OpCodes.Blt_Un,
        Code.Leave_S => OpCodes.Leave, _ => code,
    };

    private static IEnumerable<TypeDefinition> Types(IEnumerable<TypeDefinition> roots)
    {
        foreach (var type in roots)
        {
            yield return type;
            foreach (var nested in Types(type.NestedTypes)) yield return nested;
        }
    }
}
