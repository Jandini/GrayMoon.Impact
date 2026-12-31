using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Tests.Support;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class RelocatableMetadataTests
{
    [Fact]
    public void File_local_names_are_relocatable_but_generated_behavior_is_not_ignored()
    {
        using var a = new TempFolder();
        using var b = new TempFolder();
        var before = Observe(a.Path, 'A', "same");
        var relocated = Observe(b.Path, 'B', "same");
        Assert.Empty(before.Errors);
        Assert.Empty(relocated.Errors);
        Assert.NotEmpty(before.Signature);
        Assert.NotEmpty(StructureFingerprint.Differences(before.OriginalEntries, relocated.OriginalEntries));
        Assert.Equal(before.Signature, relocated.Signature);
        Assert.Equal(before.Initializers.Keys.Order(), relocated.Initializers.Keys.Order());
        Assert.NotEqual(before.Signature, Observe(b.Path, 'B', "different behavior").Signature);
        Assert.NotEqual(before.Signature, Observe(b.Path, 'B', "same", stem: "DifferentFile").Signature);
    }

    [Fact]
    public void Ambiguous_canonical_type_identity_fails_closed()
    {
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        foreach (var digit in new[] { 'A', 'B' })
            module.Types.Add(new TypeDefinition("N", Name("File", digit), TypeAttributes.NotPublic, module.TypeSystem.Object));
        var fingerprint = new StructureFingerprint();
        fingerprint.Observe(module, module.Types.ToArray());
        Assert.Empty(fingerprint.Signature);
        Assert.Contains("ambiguous", Assert.Single(fingerprint.Errors));
    }

    [Fact]
    public void Only_exact_repository_source_documents_are_relocatable_literals()
    {
        using var folder = new TempFolder();
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        var source = Path.Combine(folder.Path, "File.cs");
        File.WriteAllText(source, "// test");
        var other = Path.Combine(folder.Path, "Other.cs");
        File.WriteAllText(other, "// not a PDB document");
        var type = AddType(module, 'A', "File");
        var method = AddMethod(type, "Read", source, source);
        var normalize = RelocatableMetadata.SourcePaths(folder.Path, [type]);
        Assert.Equal("$repository/File.cs", normalize(source));
        Assert.Equal(other, normalize(other));
        Assert.Equal(source + ":1", normalize(source + ":1"));
        var literal = Name("File", 'A');
        Assert.Equal(literal, normalize(literal));
        Assert.NotEqual(literal, RelocatableMetadata.Symbol(literal));
        Assert.NotNull(method);
    }

    private static string Name(string stem, char digit) => "<" + stem + ">F" + new string(digit, 64) + "__Helper";

    private static TypeDefinition AddType(ModuleDefinition module, char digit, string stem)
    {
        var type = new TypeDefinition("N", Name(stem, digit), TypeAttributes.NotPublic | TypeAttributes.Sealed, module.TypeSystem.Object);
        module.Types.Add(type);
        return type;
    }

    private static MethodDefinition AddMethod(TypeDefinition type, string name, string literal, string source)
    {
        var method = new MethodDefinition(name, MethodAttributes.Static, type.Module.TypeSystem.String);
        type.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        var instruction = il.Create(OpCodes.Ldstr, literal);
        il.Append(instruction);
        il.Emit(OpCodes.Ret);
        method.DebugInformation.SequencePoints.Add(new SequencePoint(instruction, new Document(source))
            { StartLine = 1, StartColumn = 1, EndLine = 1, EndColumn = 2 });
        return method;
    }

    private static StructureFingerprint Observe(string root, char digit, string behavior, string stem = "File")
    {
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        var source = Path.Combine(root, "File.cs");
        File.WriteAllText(source, "// test");
        var type = AddType(module, digit, stem);
        var path = AddMethod(type, "Source", source, source);
        AddMethod(type, "Behavior", behavior, source);
        var consumer = new TypeDefinition("N", "Consumer", TypeAttributes.NotPublic, module.TypeSystem.Object);
        module.Types.Add(consumer);
        consumer.Fields.Add(new FieldDefinition("Helper", FieldAttributes.Private, type));
        var initializer = new MethodDefinition(".cctor",
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        consumer.Methods.Add(initializer);
        var il = initializer.Body.GetILProcessor();
        il.Emit(OpCodes.Call, path);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);
        var fingerprint = new StructureFingerprint();
        fingerprint.Observe(module, module.Types.ToArray(), root);
        return fingerprint;
    }
}
