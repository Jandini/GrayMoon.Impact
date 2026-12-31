using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Capture supported filesystem operands without executing or
/// re-evaluating them. Unrecognized handles, overloads and external processes
/// retain their conservative uncertainty.</summary>
internal static class RecordingOperation
{
    internal enum Kind
    {
        None, FilePath, FilePair, FileTriple, DirectoryPath, DirectoryPair,
        FileSearch, DirectoryNamesSearch, EntrySearch, StreamInstance,
        ReaderInstance, ResourceUnknown, ManagedUnknown,
    }

    internal static Kind Classify(MethodReference target, Code code)
    {
        var type = target.DeclaringType.FullName;
        var name = target.Name;
        bool StringAt(int i) => target.Parameters.Count > i && target.Parameters[i].ParameterType.FullName == "System.String";
        // A call may be valid IL but unsuitable for spill/reload (e.g. a
        // generic or managed pointer). Never guess how to reconstruct it.
        var spillable = !target.Parameters.Any(p => p.ParameterType.IsByReference ||
            p.ParameterType.IsPointer || p.ParameterType is GenericParameter);
        var pathFirst = spillable && StringAt(0) &&
            (code == Code.Call && !target.HasThis || code == Code.Newobj);
        if (type == "System.IO.File")
        {
            if (pathFirst && StringAt(1) && name is "Copy" or "Move") return Kind.FilePair;
            if (pathFirst && StringAt(1) && StringAt(2) && name == "Replace") return Kind.FileTriple;
            if (pathFirst && name is "ReadAllText" or "ReadAllBytes" or "ReadAllLines" or "ReadLines" or
                "ReadAllTextAsync" or "ReadAllBytesAsync" or "ReadAllLinesAsync" or "ReadLinesAsync" or
                "OpenRead" or "Open" or "OpenWrite" or "OpenText" or "OpenHandle" or "Create" or "CreateText" or
                "AppendText" or "WriteAllText" or "WriteAllBytes" or "WriteAllLines" or "AppendAllText" or "AppendAllLines" or
                "WriteAllTextAsync" or "WriteAllBytesAsync" or "WriteAllLinesAsync" or "AppendAllTextAsync" or "AppendAllLinesAsync" or
                "Exists" or "Delete" or "GetAttributes" or "SetAttributes" or "GetCreationTime" or "GetCreationTimeUtc" or
                "GetLastAccessTime" or "GetLastAccessTimeUtc" or "GetLastWriteTime" or "GetLastWriteTimeUtc" or
                "SetCreationTime" or "SetCreationTimeUtc" or "SetLastAccessTime" or "SetLastAccessTimeUtc" or
                "SetLastWriteTime" or "SetLastWriteTimeUtc")
                return Kind.FilePath;
            return Kind.ResourceUnknown;
        }
        if (type == "System.IO.Directory")
        {
            if (name is "GetCurrentDirectory" or "GetParent" or "GetDirectoryRoot" or "GetLogicalDrives")
                return Kind.None;
            if (!pathFirst) return Kind.ResourceUnknown;
            if (name is "Exists") return Kind.FilePath;
            if (name is "EnumerateDirectories" or "GetDirectories")
                return StringAt(1) ? Kind.DirectoryNamesSearch : Kind.FilePath;
            if (name is "EnumerateFiles" or "GetFiles")
                return StringAt(1) ? Kind.FileSearch : Kind.DirectoryPath;
            if (name is "EnumerateFileSystemEntries" or "GetFileSystemEntries")
                return StringAt(1) ? Kind.EntrySearch : Kind.DirectoryPath;
            if (name == "Move" && StringAt(1)) return Kind.DirectoryPair;
            if (name is "CreateDirectory" or "Delete" or "GetCreationTime" or "GetCreationTimeUtc" or
                "GetLastAccessTime" or "GetLastAccessTimeUtc" or "GetLastWriteTime" or "GetLastWriteTimeUtc" or
                "SetCreationTime" or "SetCreationTimeUtc" or "SetLastAccessTime" or "SetLastAccessTimeUtc" or
                "SetLastWriteTime" or "SetLastWriteTimeUtc")
                return Kind.DirectoryPath;
            return Kind.ResourceUnknown;
        }
        if (type is "System.IO.FileStream" or "System.IO.StreamReader")
        {
            if (code == Code.Newobj && pathFirst) return Kind.FilePath;
            if (name != ".ctor" && target.HasThis && spillable && code is Code.Call or Code.Callvirt)
                return type == "System.IO.FileStream" ? Kind.StreamInstance : Kind.ReaderInstance;
            return Kind.ResourceUnknown;
        }
        if (type == "System.Diagnostics.Process" && name == "Start") return Kind.ManagedUnknown;
        if (type is "System.Reflection.Emit.OpCode" or "System.Reflection.Emit.Label") return Kind.None;
        if (type.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)) return Kind.ManagedUnknown;
        if (type is "System.Runtime.InteropServices.RuntimeInformation" or "System.Runtime.InteropServices.OSPlatform" ||
            type == "System.Runtime.InteropServices.CollectionsMarshal" && name is "AsSpan" or "SetCount" ||
            type == "System.Runtime.InteropServices.MemoryMarshal" && name is "CreateSpan" or "CreateReadOnlySpan" or "AsBytes" or "Cast")
            return Kind.None;
        if (type.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal)) return Kind.ManagedUnknown;
        return Kind.None;
    }

    // Spill operands once, record paths/receiver, and reload in original
    // order. Preserve the opcode, branch/EH target, and exception behavior.
    internal static void WeavePath(MethodDefinition method, ILProcessor il, Instruction instruction,
        MethodReference target, int reason, MethodReference probe, Kind kind)
    {
        var arguments = target.Parameters.Select(p => new VariableDefinition(p.ParameterType)).ToArray();
        foreach (var local in arguments) method.Body.Variables.Add(local);
        var sequence = new List<Instruction>();
        for (var i = arguments.Length - 1; i >= 0; i--) sequence.Add(il.Create(OpCodes.Stloc, arguments[i]));
        if (kind is Kind.StreamInstance or Kind.ReaderInstance)
        {
            // The receiver remains on the stack. The probe sees a duplicate.
            sequence.Add(il.Create(OpCodes.Dup));
            sequence.Add(il.Create(OpCodes.Ldc_I4, reason));
            sequence.Add(il.Create(OpCodes.Call, probe));
        }
        else if (kind is Kind.FileSearch or Kind.DirectoryNamesSearch or Kind.EntrySearch)
        {
            sequence.Add(il.Create(OpCodes.Ldloc, arguments[0]));
            sequence.Add(il.Create(OpCodes.Ldloc, arguments[1]));
            sequence.Add(il.Create(OpCodes.Ldc_I4, reason));
            sequence.Add(il.Create(OpCodes.Call, probe));
        }
        else
        {
            var count = kind == Kind.FileTriple ? 3 : kind is Kind.FilePair or Kind.DirectoryPair ? 2 : 1;
            for (var i = 0; i < count; i++)
            {
                sequence.Add(il.Create(OpCodes.Ldloc, arguments[i]));
                sequence.Add(il.Create(OpCodes.Ldc_I4, reason));
                sequence.Add(il.Create(OpCodes.Call, probe));
            }
        }
        foreach (var local in arguments) sequence.Add(il.Create(OpCodes.Ldloc, local));
        sequence.Add(il.Create(instruction.OpCode, target));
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
