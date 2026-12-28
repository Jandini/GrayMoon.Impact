using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Analysis;

/// <summary>GI-06: files that change while the tool reads the projects.</summary>
public sealed class ChangeDuringAnalysisTests : IDisposable
{
    private readonly AnalysisFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_change_during_the_analysis_repeats_it_once()
    {
        _fixture.Git.Write("app/App.cs", "// 1");
        var gate = new WatchedGate(read =>
        {
            if (read == 1)
                _fixture.Git.Write("link/New.cs", "// new");
        });

        var result = await _fixture.AnalyzeAsync(gate);

        Assert.False(result.Plan.IsFullSuite);
        Assert.Equal("app.tests link.tests", AnalysisFixture.Names(result));
    }

    [Fact]
    public async Task Files_that_do_not_stay_the_same_select_the_full_suite()
    {
        _fixture.Git.Write("app/App.cs", "// 0");
        var gate = new WatchedGate(read => _fixture.Git.Write("app/App.cs", $"// {read}"));

        var result = await _fixture.AnalyzeAsync(gate);

        Assert.True(result.Plan.IsFullSuite);
        Assert.Equal([new SelectionReason(ReasonCodes.FilesChanged, null)], result.Plan.FullSuiteReasons);
        Assert.Equal("app.tests core.tests link.tests", AnalysisFixture.Names(result));
        // Two analyses of six projects.
        Assert.Equal(12, gate.ProjectReads);
    }
}
