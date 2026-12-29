using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Weaves only private output copies; never writes the developer's original DLLs.</summary>
internal sealed class RecordingWeaver(string root, string recorder)
{
    internal sealed record Site(string[] Sources, string? Test);
    internal List<Site> Sites { get; } = [];
    private readonly DefaultAssemblyResolver _resolver = new();

    internal void Weave(string path, bool isTest)
    {
        _resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
        using var runtime = ModuleDefinition.ReadModule(recorder);
        var probe = runtime.Types.Single(t => t.FullName == "GrayMoon.Impact.Recorder.Probe");
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters
        {
            AssemblyResolver = _resolver, ReadSymbols = true, InMemory = true,
            SymbolReaderProvider = new PortablePdbReaderProvider(),
        });
        if (module.Assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
            throw new InvalidDataException("Signed assemblies are not supported by recording.");
        var hit = module.ImportReference(probe.Methods.Single(m => m.Name == "Hit"));
        var access = module.ImportReference(probe.Methods.Single(m => m.Name == "FileAccess"));
        var uncertain = module.ImportReference(probe.Methods.Single(m => m.Name == "Uncertain"));
        foreach (var type in Types(module.Types))
        {
            if (isTest && (type.CustomAttributes.Any(a => a.AttributeType.FullName == "Xunit.CollectionDefinitionAttribute") ||
                type.Interfaces.Any(i => i.InterfaceType.FullName.StartsWith("Xunit.IClassFixture", StringComparison.Ordinal))))
                throw new InvalidDataException("Shared xUnit fixtures require an expanded recording scope.");
            foreach (var method in type.Methods.Where(m => m.HasBody && m.Body.Instructions.Count > 0))
            {
                var sources = method.DebugInformation.SequencePoints
                    .Where(p => !p.IsHidden)
                    .Select(p => p.Document.Url)
                    .Where(Path.IsPathFullyQualified)
                    .Select(p => RepoPath.FromFull(root, p))
                    .OfType<string>().Distinct(RepoPath.Comparer).ToArray();
                var test = isTest && method.CustomAttributes.Any(a =>
                    a.AttributeType.FullName is "Xunit.FactAttribute" or "Xunit.TheoryAttribute")
                    ? type.FullName.Replace('/', '+') + "." + method.Name : null;
                var id = Sites.Count;
                Sites.Add(new Site(sources, test));
                var il = method.Body.GetILProcessor();
                var original = method.Body.Instructions.ToArray();
                il.InsertBefore(original[0], il.Create(OpCodes.Ldc_I4, id));
                il.InsertBefore(original[0], il.Create(OpCodes.Call, hit));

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
                        "System.IO.StreamReader" or "System.Diagnostics.Process" ||
                        name.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) ||
                        name.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal))
                    {
                        if (instruction.Previous?.OpCode.OpCodeType == OpCodeType.Prefix)
                            throw new InvalidDataException("Unsupported prefixed resource call.");
                        var call = il.Create(instruction.OpCode, target);
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = uncertain;
                        il.InsertAfter(instruction, call);
                    }
                }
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
