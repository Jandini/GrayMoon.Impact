using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Classifies actual content access separately from metadata and opaque execution.</summary>
internal static class RecordingOperation
{
    internal enum Kind { None, FilePath, DirectoryPath, ResourceUnknown, ManagedUnknown }

    internal static Kind Classify(MethodReference target, Code code)
    {
        var type = target.DeclaringType.FullName;
        var name = target.Name;
        var pathFirst = code == Code.Call && !target.HasThis && target.Parameters.Count > 0 &&
            target.Parameters[0].ParameterType.FullName == "System.String";
        if (type == "System.IO.File")
        {
            if (pathFirst && name is "ReadAllText" or "ReadAllBytes" or "ReadAllLines" or "ReadLines" or
                "ReadAllTextAsync" or "ReadAllBytesAsync" or "ReadAllLinesAsync" or "ReadLinesAsync" or "OpenRead" or "Exists")
                return Kind.FilePath;
            return Kind.ResourceUnknown;
        }
        if (type == "System.IO.Directory")
        {
            // These inspect paths/environment, not the contents of a repository file.
            if (name is "GetCurrentDirectory" or "GetParent" or "GetDirectoryRoot" or "GetLogicalDrives")
                return Kind.None;
            if (pathFirst && name == "Exists") return Kind.FilePath;
            if (pathFirst && name is "EnumerateFiles" or "GetFiles" or "EnumerateDirectories" or "GetDirectories" or
                "EnumerateFileSystemEntries" or "GetFileSystemEntries") return Kind.DirectoryPath;
            return Kind.ResourceUnknown;
        }
        if (type is "System.IO.FileStream" or "System.IO.StreamReader") return Kind.ResourceUnknown;
        if (type == "System.Diagnostics.Process" && name == "Start") return Kind.ManagedUnknown;
        // Reading IL opcode metadata is not emitting executable code.
        if (type is "System.Reflection.Emit.OpCode" or "System.Reflection.Emit.Label") return Kind.None;
        if (type.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)) return Kind.ManagedUnknown;
        // Platform detection and a managed List<T> span do not execute native code.
        if (type is "System.Runtime.InteropServices.RuntimeInformation" or "System.Runtime.InteropServices.OSPlatform" ||
            type == "System.Runtime.InteropServices.CollectionsMarshal" && name is "AsSpan" or "SetCount" ||
            type == "System.Runtime.InteropServices.MemoryMarshal" && name is "CreateSpan" or "CreateReadOnlySpan" or "AsBytes" or "Cast")
            return Kind.None;
        if (type.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal)) return Kind.ManagedUnknown;
        return Kind.None;
    }

    // Spill the remaining arguments, duplicate the first string, record it, and
    // restore the original stack. Keep the original instruction as the branch
    // and exception-handler target. Supported APIs have ordinary value parameters.
    internal static void WeavePath(MethodDefinition method, ILProcessor il, Instruction instruction,
        MethodReference target, int reason, MethodReference probe)
    {
        var extra = target.Parameters.Skip(1).Select(p => new VariableDefinition(p.ParameterType)).ToArray();
        foreach (var local in extra) method.Body.Variables.Add(local);
        var sequence = new List<Instruction>();
        for (var i = extra.Length - 1; i >= 0; i--) sequence.Add(il.Create(OpCodes.Stloc, extra[i]));
        sequence.Add(il.Create(OpCodes.Dup));
        sequence.Add(il.Create(OpCodes.Ldc_I4, reason));
        sequence.Add(il.Create(OpCodes.Call, probe));
        foreach (var local in extra) sequence.Add(il.Create(OpCodes.Ldloc, local));
        sequence.Add(il.Create(OpCodes.Call, target));
        instruction.OpCode = sequence[0].OpCode;
        instruction.Operand = sequence[0].Operand;
        var previous = instruction;
        foreach (var next in sequence.Skip(1))
        {
            il.InsertAfter(previous, next);
            previous = next;
        }
    }
}
