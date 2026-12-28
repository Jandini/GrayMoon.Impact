using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Analysis;

/// <summary>The full suite, the empty change set, the solution and the warnings, with a real repository.</summary>
public sealed class ImpactAnalyzerTests : IDisposable
{
    private readonly AnalysisFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task All_needs_no_commit_and_no_comparison()
    {
        _fixture.Git.Git("update-ref", "-d", "HEAD");

        var result = await _fixture.AnalyzeAsync(all: true);

        Assert.True(result.Plan.IsFullSuite);
        Assert.Empty(result.Plan.FullSuiteReasons);
        Assert.Null(result.Changes);
        Assert.Equal("app.tests core.tests link.tests", AnalysisFixture.Names(result));
    }

    [Fact]
    public async Task An_empty_change_set_reads_no_project()
    {
        var gate = new WatchedGate(_ => { });

        var result = await _fixture.AnalyzeAsync(gate);

        Assert.Empty(result.Changes!.Files);
        Assert.Empty(result.Plan.Projects);
        Assert.Equal(0, gate.ProjectReads);
    }

    [Fact]
    public async Task A_solution_gives_the_number_of_other_projects_and_an_owner_outside_selects_its_full_suite()
    {
        _fixture.Git.Write("Core.slnx", """<Solution><Project Path="core.tests/core.tests.csproj" /></Solution>""");
        _fixture.Git.Commit();
        _fixture.Git.Write("app/App.cs", "");

        var result = await _fixture.AnalyzeAsync(solution: "Core.slnx");

        Assert.Equal([new SelectionReason(ReasonCodes.OwnerOutsideScope, "app/App.cs")], result.Plan.FullSuiteReasons);
        Assert.Equal("core.tests", AnalysisFixture.Names(result));
        Assert.Equal(4, result.Projects!.OtherProjectFiles.Count);
    }

    [Fact]
    public async Task Warns_about_planned_projects_on_a_platform_that_is_not_supported()
    {
        _fixture.Git.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        _fixture.Git.Commit();
        _fixture.Git.Write("app/App.cs", "");

        var result = await _fixture.AnalyzeAsync();

        Assert.Equal("app.tests/app.tests.csproj", Assert.Single(result.Warnings, warning => warning.Code == WarningCodes.MtpNotSupported).Path);
    }
}
