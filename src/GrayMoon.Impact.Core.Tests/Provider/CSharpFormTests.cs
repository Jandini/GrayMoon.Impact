using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Provider;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Provider;

/// <summary>
/// The C# forms of evidence/provider-capability.md. In each one, a type U uses a type L, and a test uses U. The forms that
/// the provider does not follow are the known gaps of the class level, which the documents list.
/// </summary>
public sealed class CSharpFormTests : ProviderFixture
{
    private sealed record Form(int Number, bool IsFound, string Leaf, string[] Users);

    private static readonly Form[] Forms =
    [
        new(1, true, """namespace W; public class L1 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U1 { public int M() => new L1().Go(); }"""]), // control
        new(2, false, """namespace W; public class L2 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public partial class U2 { public int M() => N(); }""", """namespace W; public partial class U2 { private int N() => new L2().Go(); }"""]), // partialOther
        new(3, true, """namespace W; public class L3 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U3 { public int M() { L3 l = new(); return l.Go(); } }"""]), // targetNew
        new(4, true, """namespace W; public class L4 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U4 { private L4 l = new(); public int M() => l.Go(); }"""]), // fieldTargetNew
        new(5, true, """namespace W; public class L5 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U5 { public int M() => L5.S(); }"""]), // staticCall
        new(6, true, """namespace W; public class L6 { public int Go() => 1; public static int S() => 1; }""", ["""using static W.L6; namespace W; public class U6 { public int M() => S(); }"""]), // usingStatic
        new(7, true, """namespace W; public class L7 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U7 { public Func<int> M() => L7.S; }"""]), // methodGroup
        new(8, true, """namespace W; public class L8 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U8 { public static readonly Func<int> F = () => L8.S(); }"""]), // lambdaField
        new(9, true, """namespace W; public class L9 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U9 { public int M() { return I(); int I() => L9.S(); } }"""]), // localFunc
        new(10, true, """namespace W; public class L10 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U10 { public int V { get; } = L10.S(); }"""]), // propInit
        new(11, true, """namespace W; public class L11 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U11 { public int this[int i] => L11.S(); }"""]), // indexer
        new(12, true, """namespace W; public class L12 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U12 { public static int operator +(U12 a, int b) => L12.S(); }"""]), // operatorBody
        new(13, true, """namespace W; public class L13 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U13 { public static int V; static U13() { V = L13.S(); } }"""]), // staticCtor
        new(14, true, """namespace W; public class L14 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U14 { public event Action E = () => { }; public U14() { E += () => L14.S(); } }"""]), // eventHandler
        new(15, true, """namespace W; public class L15 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U15 { ~U15() { L15.S(); } }"""]), // destructor
        new(16, false, """namespace W; public class L16 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U16 { public object M() => new List<L16>(); }"""]), // genericArg
        new(17, false, """namespace W; public interface L17 { }""", ["""namespace W; public class U17 { public void M<T>() where T : L17 { } }"""]), // constraint
        new(18, false, """namespace W; public class L18 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U18 { public Type M() => typeof(L18); }"""]), // typeofUse
        new(19, false, """namespace W; public class L19 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U19 { public bool M(object o) => o is L19; }"""]), // pattern
        new(20, false, """namespace W; public class L20 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U20 { public int M(object o) => o switch { L20 => 1, _ => 0 }; }"""]), // switchPat
        new(21, false, """namespace W; public class L21 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U21 { public object M(object o) => (L21)o; }"""]), // cast
        new(22, true, """namespace W; public class L22 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U22 { public int M(L22 l) => 1; }"""]), // param
        new(23, true, """namespace W; public class L23 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U23 { public L23? M() => null; }"""]), // ret
        new(24, false, """namespace W; public class L24Attribute : Attribute { }""", ["""namespace W; [L24] public class U24 { }"""]), // attribute
        new(25, false, """namespace W; public static class L25 { public const int K = 4; }""", ["""namespace W; public class U25 { public int M(int x = L25.K) => x; }"""]), // memberConst
        new(26, true, """namespace W; public enum L26 { A, B }""", ["""namespace W; public class U26 { public int M() => (int)L26.B; }"""]), // enumMember
        new(27, true, """namespace W; public static class L27 { public const string K = "a"; }""", ["""namespace W; public class U27 { public string M() => $"{L27.K}"; }"""]), // constInterp
        new(28, true, """namespace W; public static class L28 { public static int Ex28(this string s) => 1; }""", ["""namespace W; public class U28 { public int M() => "a".Ex28(); }"""]), // extProp
        new(29, true, """namespace W; public class L29 { protected int Q() => 1; }""", ["""namespace W; public class Mid29 : L29 { }""", """namespace W; public class U29 : Mid29 { public int M() => Q(); }"""]), // inheritedCall
        new(30, true, """namespace W; public class L30 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class F30 { public L30 Make() => new(); }""", """namespace W; public class U30 { public int M() { var x = new F30().Make(); return x.Go(); } }"""]), // varChain
        new(31, true, """namespace W; public class L31 : I31 { public int G() => 1; }""", ["""namespace W; public interface I31 { int G(); }""", """namespace W; public class U31(I31? i = null) { public int M() => i!.G(); }"""]), // ifaceDispatch
        new(32, true, """namespace W; public class L32 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U32(int x) { private readonly int y = L32.S() + x; public U32() : this(1) { } public int Y => y; }"""]), // primaryCtor
        new(33, false, """namespace W; public class L33 { public int Go() => 1; public static int S() => 1; }""", ["""namespace W; public class U33(int x) { public int X = x; public U33() : this(L33.S()) { } }"""]), // ctorChain
        new(34, false, """namespace W; public record L34(int A);""", ["""namespace W; public class U34 { public object M(object o) => ((L34)o) with { A = 2 }; }"""]), // recordWith
        new(35, true, """namespace W; public class L35 { public int Go() => 1; public static int S() => 1; }""", ["""using Z = W.L35; namespace W; public class U35 { public int M() => Z.S(); }"""]), // alias
        new(36, true, """namespace W; public class L36 { public class In { public static int S() => 1; } }""", ["""namespace W; public class U36 { public int M() => L36.In.S(); }"""]), // nested
    ];

    [ProviderFact]
    public async Task The_provider_follows_the_known_forms_and_no_other()
    {
        // For "using W" the provider makes a link to the first file of this namespace, which is then this file.
        WriteCode("lib/A.cs", "namespace W; public class A { }");
        foreach (var form in Forms)
        {
            WriteCode($"lib/L{form.Number}.cs", form.Leaf);
            for (var index = 0; index < form.Users.Length; index++)
                WriteCode($"lib/U{form.Number}{(index == 0 ? "" : "b")}.cs", form.Users[index]);
            WriteCode($"lib.tests/U{form.Number}Tests.cs", $"using W; using Xunit; namespace T; public class U{form.Number}Tests {{ [Fact] public void T() {{ Assert.NotNull(new U{form.Number}()); }} }}");
        }

        CreateIndex();
        var provider = new CodeGraphAdapter(new ProcessGate(), Command, Git.Root);
        var status = await provider.ReadStatusAsync(default);
        var found = new bool[Forms.Length];
        await Parallel.ForAsync(0, Forms.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (index, token) =>
        {
            var tests = await provider.ReadAffectedTestsAsync($"lib/L{Forms[index].Number}.cs", ["lib.tests"], status, token);
            Assert.True(tests.Count == 0 || tests.SequenceEqual([$"lib.tests/U{Forms[index].Number}Tests.cs"]), string.Join(' ', tests));
            found[index] = tests.Count > 0;
        });

        Assert.Equal(Forms.Where(form => form.IsFound).Select(form => form.Number), Forms.Where((_, index) => found[index]).Select(form => form.Number));
    }
}
