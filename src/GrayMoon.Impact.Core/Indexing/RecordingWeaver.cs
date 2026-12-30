using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Weaves only private output copies; never writes the developer's original DLLs.</summary>
internal sealed class RecordingWeaver(string root, string recorder)
{
    internal sealed record Site(string[] Sources, string? Test, bool IsTheory = false, string[]? Groups = null);
    internal List<Site> Sites { get; } = [];
    private readonly HashSet<string> _fixtureTypes = new(StringComparer.Ordinal);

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
        var uncertain = module.ImportReference(probe.Methods.Single(m => m.Name == "Uncertain"));
        var resourceUnknown = module.ImportReference(probe.Methods.Single(m => m.Name == "ResourceUncertain"));
        var types = Types(module.Types).ToArray();
        var testAttributes = new XunitAttributeClassifier();
        var groups = new RecordingGroups(types, isTest, _fixtureTypes);
        // Implicit constructors, auto-property accessors and compiler-generated
        // helpers often have no visible sequence point of their own. Associate
        // them with all known documents of the containing type (including partial
        // declarations), then its enclosing type, rather than making every test
        // that constructs an object uncertain about unrelated resources.
        string[] Documents(MethodDefinition method) => method.DebugInformation.SequencePoints
            .Select(p => p.Document.Url)
            .Where(Path.IsPathFullyQualified)
            .Select(p => RepoPath.FromFull(root, p))
            .OfType<string>().Distinct(RepoPath.Comparer).ToArray();
        var typeDocuments = types.ToDictionary(t => t,
            t => t.Methods.SelectMany(Documents).Distinct(RepoPath.Comparer).ToArray());
        var moduleDocuments = typeDocuments.Values.SelectMany(x => x)
            .Distinct(RepoPath.Comparer).ToArray();

        string[] Sources(MethodDefinition method)
        {
            var direct = Documents(method);
            if (direct.Length != 0) return direct;
            for (var owner = method.DeclaringType; owner is not null; owner = owner.DeclaringType)
                if (typeDocuments.TryGetValue(owner, out var documents) && documents.Length != 0)
                    return documents;
            // Generated standalone helpers can lack any type-level symbols.
            // A module-wide mapping is conservative for source changes, without
            // incorrectly implying an unknown external resource dependency.
            return moduleDocuments;
        }
        foreach (var type in types)
        {
            foreach (var method in type.Methods.Where(m => m.HasBody && m.Body.Instructions.Count > 0))
            {
                var sources = Sources(method);
                var kind = isTest ? testAttributes.Classify(method) : XunitTestKind.None;
                var test = kind != XunitTestKind.None
                    ? type.FullName.Replace('/', '+') + "." + method.Name : null;
                var id = Sites.Count;
                var il = method.Body.GetILProcessor();
                var original = method.Body.Instructions.ToArray();
                Sites.Add(new Site(sources, test, kind == XunitTestKind.Theory, groups.Uses(method, test is not null, original)));
                var entry = il.Create(OpCodes.Ldc_I4, id);
                il.InsertBefore(original[0], entry);
                il.InsertBefore(original[0], il.Create(OpCodes.Call, test is not null ? testHit : hit));

                // Preserve branch and EH targets by replacing the original call instruction
                // in place; only one-string static call signatures can be duplicated safely.
                foreach (var instruction in original)
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj) ||
                        instruction.Operand is not MethodReference target) continue;
                    var name = target.DeclaringType.FullName;
                    if (instruction.OpCode.Code == Code.Call && !target.HasThis &&
                        target.Parameters.Count == 1 && target.Parameters[0].ParameterType.FullName == "System.String" &&
                        name is "System.IO.File" or "System.IO.Directory" &&
                        target.Name is "ReadAllText" or "ReadAllBytes" or "ReadAllLines" or "OpenRead" or
                            "Exists" or "EnumerateFiles" or "GetFiles" or "EnumerateDirectories" or "GetDirectories" &&
                        instruction.Previous?.OpCode.OpCodeType != OpCodeType.Prefix)
                    {
                        var call = il.Create(OpCodes.Call, target);
                        instruction.OpCode = OpCodes.Dup;
                        instruction.Operand = null;
                        var record = il.Create(OpCodes.Call, access);
                        il.InsertAfter(instruction, record);
                        il.InsertAfter(record, call);
                    }
                    else if (name is "System.IO.File" or "System.IO.Directory" or "System.IO.FileStream" or
                        "System.IO.StreamReader" || name == "System.Diagnostics.Process" && target.Name == "Start" ||
                        name.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) ||
                        name.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal))
                    {
                        if (instruction.Previous?.OpCode.OpCodeType == OpCodeType.Prefix)
                            throw new InvalidDataException("Unsupported prefixed resource call.");
                        var call = il.Create(instruction.OpCode, target);
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = name is "System.IO.File" or "System.IO.Directory" or "System.IO.FileStream" or "System.IO.StreamReader"
                            ? resourceUnknown : uncertain;
                        il.InsertAfter(instruction, call);
                    }
                }
                if (groups.Scope(method) is { } group)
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
