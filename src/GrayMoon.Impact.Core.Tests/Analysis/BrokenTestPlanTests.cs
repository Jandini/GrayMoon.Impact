using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Analysis;

/// <summary>GI-80 for the project level: each change breaks a test of each expected project.</summary>
public sealed class BrokenTestPlanTests : IDisposable
{
    private readonly AnalysisFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData("direct reference", "app.tests")]
    [InlineData("transitive reference and linked file", "app.tests core.tests link.tests")]
    [InlineData("deleted file", "app.tests core.tests link.tests")]
    [InlineData("untracked test project", "new.tests")]
    public async Task The_plan_contains_each_test_that_the_change_breaks(string change, string expected)
    {
        switch (change)
        {
            case "direct reference":
                _fixture.Git.Write("app/App.cs", "public static class App { public static int Sum => 0; }");
                break;
            case "transitive reference and linked file":
                _fixture.Git.Write("core/Number.cs", "public static class Number { public static int One => 5; }");
                break;
            case "deleted file":
                _fixture.Git.Delete("core/Extra.cs");
                break;
            default:
                _fixture.AddTests("new.tests", "../core/Core.csproj", "Number.One == 7");
                break;
        }

        var result = await _fixture.AnalyzeAsync();

        Assert.Equal(change == "deleted file", result.Plan.IsFullSuite);
        Assert.Equal(expected, AnalysisFixture.Names(result));
    }
}
