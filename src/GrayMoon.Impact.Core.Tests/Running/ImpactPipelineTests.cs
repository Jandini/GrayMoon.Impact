using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Running;

/// <summary>From a real change to the exit code.</summary>
public abstract class ImpactPipelineTests : IDisposable
{
    private protected AnalysisFixture Fixture { get; } = new();

    public void Dispose() => Fixture.Dispose();

    private protected Task<ImpactReport> ExecuteAsync(
        ImpactMode mode, bool all = false, string? from = null, bool ci = false, string? solution = null, IProgressObserver? observer = null, CancellationToken cancellationToken = default) =>
        new ImpactPipeline(new ProcessGate(), observer).ExecuteAsync(
            new ImpactRequest(mode, new AnalysisRequest(Fixture.Git.Root)
            {
                All = all,
                AllowChanges = mode != ImpactMode.Analyze,
                Comparison = new ComparisonRequest(from),
                Solution = solution is null ? null : Path.Combine(Fixture.Git.Root, solution),
            })
            {
                IsCi = ci,
            },
            cancellationToken);

    private protected sealed class Observer(Action<int> projectStarted) : IProgressObserver
    {
        public void AnalysisStarted()
        {
        }

        public void ProjectStarted(string path, int number, int count) => projectStarted(number);

        public void ProjectEnded(ProjectRun run)
        {
        }
    }
}

public sealed class ImpactPipelineRunTests : ImpactPipelineTests
{
    [Fact]
    public async Task A_change_that_breaks_a_test_fails_this_test_in_the_run()
    {
        Fixture.Git.Write("app/App.cs", "public static class App { public static int Sum => 0; }");

        var report = await ExecuteAsync(ImpactMode.Run);

        Assert.Equal((ImpactOutcome.TestsFailed, ImpactExitCode.TestFailed), (report.Outcome, report.ExitCode));
        var run = Assert.Single(report.Runs!);
        Assert.Equal("app.tests/app.tests.csproj", run.Path);
        Assert.Equal("T.Holds", Assert.Single(run.Tests).Name);
    }
}

public sealed class ImpactPipelineShadowTests : ImpactPipelineTests
{
    [Fact]
    public async Task A_shadow_run_finds_a_failed_test_that_the_plan_does_not_contain()
    {
        // This test reads a source file, and no project reference shows it.
        var file = Path.Combine(Fixture.Git.Root, "core", "Number.cs");
        Fixture.Git.Write("alone/Alone.csproj", Library());
        Fixture.AddTests("alone.tests", "../alone/Alone.csproj", $"System.IO.File.ReadAllText(@\"{file}\").Contains(\"One => 1\")");
        Fixture.Git.Commit();
        Fixture.Git.Write("core/Number.cs", "public static class Number { public static int One => 3; }");

        var report = await ExecuteAsync(ImpactMode.Shadow);

        Assert.Equal((ImpactOutcome.TestsFailed, ImpactExitCode.TestFailed), (report.Outcome, report.ExitCode));
        Assert.Equal(
            ["alone.tests Missed", "app.tests Included", "core.tests Included", "link.tests Included"],
            report.Runs!.Select(run => $"{Path.GetDirectoryName(run.Path)} {ShadowComparison.Compare(report.Analysis!.Plan, run, Assert.Single(run.Tests))}"));
    }

    [Fact]
    public async Task A_shadow_run_starts_the_full_suite_when_the_diff_is_empty()
    {
        var report = await ExecuteAsync(ImpactMode.Shadow, from: "HEAD", ci: true);

        Assert.Empty(report.Analysis!.Plan.Projects);
        Assert.Equal((ImpactOutcome.Passed, 3), (report.Outcome, report.Runs!.Count));
    }

    [Fact]
    public async Task A_shadow_run_starts_the_full_suite_also_when_the_plan_is_empty()
    {
        Fixture.Git.Write("README.md", "new");

        var report = await ExecuteAsync(ImpactMode.Shadow);

        Assert.Empty(report.Analysis!.Plan.Projects);
        Assert.Equal((ImpactOutcome.Passed, 3), (report.Outcome, report.Runs!.Count));
    }
}

public sealed class ImpactPipelineFailureTests : ImpactPipelineTests
{
    [Fact]
    public async Task A_failed_build_has_priority_and_each_other_project_still_starts()
    {
        // app.tests: failed test. core.tests: failed build. link.tests: passed.
        Fixture.Git.Write("app.tests/T.cs", "public class T { [Xunit.Fact] public void Holds() => Xunit.Assert.True(false); }");
        Fixture.Git.Write("core.tests/T.cs", "public class T { int");
        Fixture.Git.Write("link.tests/data.txt", "");

        var report = await ExecuteAsync(ImpactMode.Run);

        Assert.Equal((ImpactOutcome.BuildOrRunnerFailed, ImpactExitCode.BuildOrRunner), (report.Outcome, report.ExitCode));
        Assert.Equal(
            [ProjectRunStatus.TestsFailed, ProjectRunStatus.BuildFailed, ProjectRunStatus.Passed],
            report.Runs!.Select(run => run.Status));
    }
}

public sealed class ImpactPipelineStopTests : ImpactPipelineTests
{
    [Fact]
    public async Task A_cancellation_keeps_the_results_of_the_projects_that_ended()
    {
        using var cancel = new CancellationTokenSource();

        var report = await ExecuteAsync(ImpactMode.Run, all: true, cancellationToken: cancel.Token, observer: new Observer(number =>
        {
            if (number == 2)
                cancel.Cancel();
        }));

        Assert.Equal((ImpactOutcome.Cancelled, ImpactExitCode.Cancelled), (report.Outcome, report.ExitCode));
        Assert.Equal("app.tests/app.tests.csproj", Assert.Single(report.Runs!).Path);
        Assert.Equal(3, report.Analysis!.Plan.Projects.Count);
    }
}

public sealed class ImpactPipelinePlanTests : ImpactPipelineTests
{
    [Theory]
    [InlineData(ImpactMode.Analyze, ImpactExitCode.Success)]
    [InlineData(ImpactMode.DryRun, ImpactExitCode.Prerequisite)]
    [InlineData(ImpactMode.Run, ImpactExitCode.Prerequisite)]
    public async Task A_planned_project_on_a_platform_that_is_not_supported_starts_no_test(ImpactMode mode, ImpactExitCode exitCode)
    {
        Fixture.Git.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        Fixture.Git.Write("Core.slnx", """<Solution><Project Path="core.tests/core.tests.csproj" /></Solution>""");

        var report = await ExecuteAsync(mode, solution: "Core.slnx");

        Assert.Equal(exitCode, report.ExitCode);
        Assert.Null(report.Runs);
        if (exitCode != ImpactExitCode.Success)
            Assert.Contains("core.tests/core.tests.csproj", report.Error);
    }

    [Fact]
    public async Task No_change_and_no_affected_test_are_different_outcomes()
    {
        var noChange = await ExecuteAsync(ImpactMode.Run);
        var noChangeInCi = await ExecuteAsync(ImpactMode.Run, from: "HEAD", ci: true);
        var error = await Assert.ThrowsAsync<ImpactException>(() => ExecuteAsync(ImpactMode.Run, ci: true));
        Fixture.Git.Write("README.md", "new");
        var inert = await ExecuteAsync(ImpactMode.Analyze, ci: true);

        Assert.Equal(ImpactOutcome.NoChange, noChange.Outcome);
        Assert.Equal(ImpactOutcome.NoChange, noChangeInCi.Outcome);
        Assert.Equal(ImpactExitCode.CommandLine, error.ExitCode);
        Assert.Equal(ImpactOutcome.NoAffectedTests, inert.Outcome);
    }

    [Fact]
    public async Task A_missing_base_and_a_damaged_project_have_their_exit_codes()
    {
        var prerequisite = await ExecuteAsync(ImpactMode.Run, from: "no-such-branch");
        Fixture.Git.Write("core/Core.csproj", "<Project");
        var analysis = await ExecuteAsync(ImpactMode.Run, all: true);

        Assert.Equal((ImpactOutcome.PrerequisiteMissing, ImpactExitCode.Prerequisite), (prerequisite.Outcome, prerequisite.ExitCode));
        Assert.Equal((ImpactOutcome.AnalysisFailed, ImpactExitCode.Analysis), (analysis.Outcome, analysis.ExitCode));
        Assert.Contains("Core.csproj", analysis.Error);
    }
}
