using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Selection.FineGrained;

/// <summary>Real detached builds, VSTest discovery, filters and TRX. Not a mocked scanner.</summary>
public sealed class FineGrainedIntegrationTests : IDisposable
{
    private readonly GitFixture _git = new();

    public void Dispose() => _git.Dispose();

    [Fact]
    public async Task A_resource_edit_runs_a_file_reader_without_an_IL_change()
    {
        _git.Write(".gitignore", "**/bin/\n**/obj/\n");
        _git.Write("app/App.csproj", Library());
        _git.Write("app/data.js", "one");
        _git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        _git.Write("tests/Tests.cs", """
            namespace Demo;
            public class Tests
            {
                [Xunit.Fact] public void Reader() => Xunit.Assert.Equal("one",
                    System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "../../../../app/data.js")));
                [Xunit.Fact] public void Independent() => Xunit.Assert.True(true);
            }
            """);
        _git.Commit();
        _git.Write("app/data.js", "two");
        var report = await new ImpactPipeline(new ProcessGate()).ExecuteAsync(
            new ImpactRequest(ImpactMode.Run, new AnalysisRequest(_git.Root) { AllowChanges = true })
            { ExperimentalTestSelection = true }, default);

        Assert.NotNull(report.Analysis);
        Assert.True(report.Analysis.Plan.MethodSelections.TryGetValue("tests/Tests.csproj", out var selection),
            string.Join("\n", report.Analysis.Warnings.Select(w => w.Message)) + "\n" + report.Error);
        Assert.NotNull(selection);
        Assert.Equal("Demo.Tests.Reader", Assert.Single(selection.Methods).Key);
        Assert.Equal(ImpactOutcome.TestsFailed, report.Outcome);
        Assert.Equal("Demo.Tests.Reader", Assert.Single(Assert.Single(report.Runs!).Tests).Name);
    }

    [Fact]
    public async Task A_method_edit_runs_the_dependent_fact_not_the_unrelated_fact()
    {
        _git.Write(".gitignore", "**/bin/\n**/obj/\n");
        _git.Write("app/App.csproj", Library());
        _git.Write("app/Number.cs", "namespace Demo; public static class Number { public static int Get() => 1; }");
        _git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        _git.Write("tests/Tests.cs", """
            namespace Demo;
            public class Tests
            {
                [Xunit.Fact] public void Dependent() => Xunit.Assert.Equal(1, Number.Get());
                [Xunit.Fact] public void Independent() => Xunit.Assert.True(true);
            }
            """);
        var head = _git.Commit();
        _git.Write("app/Number.cs", "namespace Demo; public static class Number { public static int Get() => 2; }");

        var report = await new ImpactPipeline(new ProcessGate()).ExecuteAsync(
            new ImpactRequest(ImpactMode.Run, new AnalysisRequest(_git.Root) { AllowChanges = true })
            { ExperimentalTestSelection = true }, default);

        Assert.NotNull(report.Analysis);
        Assert.True(report.Analysis.Plan.MethodSelections.TryGetValue("tests/Tests.csproj", out var selection),
            string.Join("\n", report.Analysis.Warnings.Select(w => w.Message)) + "\n" + report.Error);
        Assert.NotNull(selection);
        Assert.Equal("Demo.Tests.Dependent", Assert.Single(selection.Methods).Key);
        Assert.Equal(ImpactOutcome.TestsFailed, report.Outcome);
        Assert.Equal("Demo.Tests.Dependent", Assert.Single(Assert.Single(report.Runs!).Tests).Name);
        Assert.Equal(head, _git.Git("rev-parse", "HEAD").Trim());
    }
}
