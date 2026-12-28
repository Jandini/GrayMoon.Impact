using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Tests.Selection;

public sealed class CSharpFileTests
{
    private const string Test = "{ [Fact] public void M() { } }";

    private static string? Types(string text) =>
        CSharpFile.Read(text).Types is { } types ? string.Join(' ', types.Select(type => (type.IsConcreteTestClass ? "test:" : "") + type.Name)) : null;

    [Theory]
    [InlineData("public class A " + Test, "test:A")]
    [InlineData("namespace N.M; public sealed class A " + Test, "test:N.M.A")]
    [InlineData("namespace N { namespace M { public class A " + Test + " } public class B " + Test + " }", "test:N.M.A test:N.B")]
    [InlineData("namespace N; public class A(int x) : Base(x), IDisposable " + Test, "test:N.A")]
    [InlineData("[Collection(\"x\")] public class A { [Trait(\"a\", \"]\"), Theory(Skip = \"b\")] public void M() { } }", "test:A")]
    [InlineData("public class A { [Xunit.Fact] public void M() { } }", "test:A")]
    [InlineData("public class A { [Xunit.FactAttribute] public void M() { } }", "A")]
    [InlineData("public class A { [Fact] public void M<T>() where T : class { Action a = delegate { }; } }", "test:A")]
    public void Finds_a_concrete_test_class(string text, string expected) => Assert.Equal(expected, Types(text));

    [Theory]
    [InlineData("public class A { }", "A")]
    [InlineData("class A " + Test, "A")]
    [InlineData("public abstract class A " + Test, "A")]
    [InlineData("public static class A " + Test, "A")]
    [InlineData("public partial class A " + Test, "A")]
    [InlineData("public class A<T> " + Test, "A")]
    [InlineData("public struct A " + Test, "A")]
    [InlineData("public class A { public class B " + Test + " }", "A A+B")]
    [InlineData("public class A { [Fact] public void M() { } private sealed class B { } }", "test:A A+B")]
    [InlineData("public class A { [InlineData(typeof(Fact))] public void M() { } }", "A")]
    [InlineData("public record A(int X); public record struct B(int X); public enum C { X } public interface D { }", "A B C D")]
    [InlineData("public class A { int record = 1; void M() { var x = record; } }", "A")]
    [InlineData("public delegate void A(); public class B " + Test, " test:B")]
    [InlineData("", "")]
    public void Each_other_type_is_not_a_concrete_test_class(string text, string expected) => Assert.Equal(expected, Types(text));

    [Theory]
    [InlineData("// class X {\n/* class Y { */ public class A " + Test)]
    [InlineData("public class A { [Fact] public void M() { var a = \"class X {\"; var b = '{'; var c = '\\''; var d = \"\\\"{\"; } }")]
    [InlineData("public class A { [Fact] public void M() { var a = @\"\\\"; var b = @\"\"\"{\"; var c = $@\"{{ {1} \"\"\"; } }")]
    [InlineData("public class A { [Fact] public void M() { var a = $\"{{ {(true ? \"}\" : \"{\")} }}\"; var b = $\"{1:x}\"; } }")]
    [InlineData("public class A { [Fact] public void M() { var a = \"\"\"\n class X { \" \n\"\"\"; var b = $$\"\"\"\"{{1}} \"\"\" class Y {\"\"\"\"; } }")]
    [InlineData("#nullable enable\n#region class X {\npublic class A " + Test + "\n#endregion\n#pragma warning disable X")]
    [InlineData("\uFEFFpublic class A { [Fact] public void @class() { } }")]
    public void Text_in_comments_strings_and_lines_for_the_compiler_is_not_code(string text) => Assert.Equal("test:A", Types(text));

    [Theory]
    [InlineData("#if DEBUG\npublic class A " + Test + "\n#endif")]
    [InlineData("public class A { [Fact] public void M() { }")]
    [InlineData("public class A " + Test + " }")]
    [InlineData("public class A { string a = \"x; }")]
    [InlineData("public class A { /* }")]
    [InlineData("public class A { string a = @\"x; }")]
    [InlineData("public class A { string a = \"\"\"x\"; }")]
    [InlineData("public class A { string a = $\"{ x; }")]
    [InlineData("public class @A " + Test)]
    [InlineData("public class \\u0041 " + Test)]
    [InlineData("public class")]
    [InlineData("public class A { void M( { } }")]
    public void A_text_that_it_does_not_understand_has_no_list_of_types(string text) => Assert.Null(Types(text));

    [Fact]
    public void Names_and_the_word_partial()
    {
        var file = CSharpFile.Read("// partial Comment\nclass A { string s = \"Text\"; }");

        Assert.Equal(["A", "class", "s", "string"], file.Names.Order(StringComparer.Ordinal));
        Assert.True(file.HasPartialWord);
        Assert.False(file.HasTests);
        Assert.False(CSharpFile.Read("class A { int partially; int impartial; }").HasPartialWord);
        Assert.True(CSharpFile.Read("#if X\n[Theory]\n#endif").HasTests);
    }
}
