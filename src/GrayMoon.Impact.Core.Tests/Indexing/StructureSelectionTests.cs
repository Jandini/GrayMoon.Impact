using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Selection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class StructureSelectionTests
{
    [Fact]
    public void Literal_initializer_value_is_not_a_shape_change_but_its_consumers_are_selected()
    {
        var old = Fingerprint("old", referenced: true);
        var next = Fingerprint("new", referenced: true);
        Assert.NotEmpty(old.Signature);
        Assert.Equal(old.Signature, next.Signature);
        Assert.Single(StructureFingerprint.Differences(old.OriginalEntries, next.OriginalEntries));
        var key = Assert.Single(old.Initializers).Key;
        Assert.True(old.Initializers[key].Referenced);
        var baseline = Project(old, new() { [key] = new([], false, false, PostingSet.Encode(4, [1])) });
        var result = StructureSelection.Widen(baseline, next, Filter());
        Assert.NotNull(result.Filter);
        Assert.Equal(["T.A", "T.B", "T.C"], result.Filter.Methods.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("2 additional", result.Reason);
        Assert.Null(StructureSelection.Widen(Project(old, new()), next, Filter()).Filter);
    }

    [Fact]
    public void Unreferenced_literal_initializer_includes_uncertain_tests_without_widening_every_test()
    {
        var old = Fingerprint("old");
        var next = Fingerprint("new");
        var result = StructureSelection.Widen(Project(old, new()), next, Filter());
        Assert.NotNull(result.Filter);
        Assert.Equal(["T.A", "T.C"], result.Filter.Methods.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Behavioral_initializer_and_type_shape_changes_remain_full_project_fallbacks()
    {
        var old = Fingerprint("old", behavioral: true);
        var next = Fingerprint("new", behavioral: true);
        Assert.NotEqual(old.Signature, next.Signature);
        Assert.Empty(old.Initializers);
        Assert.Null(StructureSelection.Widen(Project(old, new()), next, Filter()).Filter);
        var changedShape = Fingerprint("old", addField: true);
        var original = Fingerprint("old");
        Assert.NotEqual(original.Signature, changedShape.Signature);
        Assert.Null(StructureSelection.Widen(Project(original, new()), changedShape, Filter()).Filter);
    }

    [Fact]
    public void Initializer_values_and_reference_flags_roundtrip_in_compact_index()
    {
        using var folder = new GrayMoon.Impact.Core.Tests.Support.TempFolder();
        var old = Fingerprint("old", referenced: true);
        var p = Project(old, new());
        var index = new DependencyIndex(IndexStore.Version, folder.Path, new string('a', 40), "Debug", [p.Project], [p]);
        var file = Path.Combine(folder.Path, "index.gmi");
        CompactIndexCodec.Write(file, index);
        var actual = Assert.Single(CompactIndexCodec.Read(file).Recordings);
        Assert.Equal(p.StructureSignature, actual.StructureSignature);
        Assert.Equal(Assert.Single(p.Initializers), Assert.Single(actual.Initializers));
    }

    private static MethodSelection Filter() => new("FullyQualifiedName=T.A",
        new Dictionary<string, int>(StringComparer.Ordinal) { ["T.A"] = 1 }, 4) { RequiresBuild = true };

    private static RecordedProject Project(StructureFingerprint fingerprint, Dictionary<string, ScopeObservation> scopes) =>
        new("T.csproj", ["T.A", "T.B", "T.C", "T.D"], [1, 1, 1, 1],
            new(RepoPath.Comparer), PostingSet.Encode(4, [2]), PostingSet.Encode(4, []),
            scopes: scopes, structureSignature: fingerprint.Signature, initializers: fingerprint.Initializers);

    private static StructureFingerprint Fingerprint(string value, bool referenced = false,
        bool behavioral = false, bool addField = false)
    {
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        var type = new TypeDefinition("", "BuildInformation", TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed,
            module.TypeSystem.Object);
        module.Types.Add(type);
        var field = new FieldDefinition("Version", FieldAttributes.Assembly | FieldAttributes.Static, module.TypeSystem.String);
        type.Fields.Add(field);
        if (addField) type.Fields.Add(new FieldDefinition("Other", FieldAttributes.Static, module.TypeSystem.String));
        var initializer = new MethodDefinition(".cctor",
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        type.Methods.Add(initializer);
        var il = initializer.Body.GetILProcessor();
        il.Emit(OpCodes.Ldstr, value);
        if (behavioral)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Pop);
        }
        il.Emit(OpCodes.Stsfld, field);
        il.Emit(OpCodes.Ret);
        var consumer = new TypeDefinition("", "Consumer", TypeAttributes.NotPublic, module.TypeSystem.Object);
        module.Types.Add(consumer);
        var read = new MethodDefinition("Read", MethodAttributes.Static, module.TypeSystem.String);
        consumer.Methods.Add(read);
        var body = read.Body.GetILProcessor();
        if (referenced) body.Emit(OpCodes.Ldsfld, field);
        else body.Emit(OpCodes.Ldnull);
        body.Emit(OpCodes.Ret);
        var fingerprint = new StructureFingerprint();
        fingerprint.Observe(module, module.Types.ToArray());
        Assert.Empty(fingerprint.Errors);
        return fingerprint;
    }
}
