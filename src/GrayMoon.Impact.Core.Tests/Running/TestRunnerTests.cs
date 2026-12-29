using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Running;

/// <summary>Starts real test projects. One restored project serves each case, because a restore takes the most time.</summary>
public abstract class TestRunnerTests : IDisposable
{
    private readonly TempFolder _folder = new();

    protected TestRunnerTests() => _folder.Write("t/T.csproj", Library(XunitOnVsTest));

    public void Dispose() => _folder.Dispose();

    private protected Task<ProjectRun> RunAsync(string members, TimeSpan? timeout = null, int frameworks = 1, string? configuration = null, IProcessGate? gate = null, string[]? classes = null)
    {
        _folder.Write("t/T.cs", $"using System; using System.Threading; using Xunit; namespace N; public class T {{ {members} }}");
        var project = new Project("t/T.csproj", new HashSet<string>(), [], IsTestProject: true, UsesMtp: false) { TestFrameworkCount = frameworks };
        return new TestRunner(gate ?? new ProcessGate()).RunAsync(_folder.Path, project, classes, configuration, timeout, default);
    }
}

public sealed class TestRunnerResultTests : TestRunnerTests
{
    [Fact]
    public async Task Separates_passed_failed_and_skipped_tests()
    {
        const string pass = "[Fact] public void P() { } [Fact(Skip = \"later\")] public void S() { }";

        var passed = await RunAsync(pass, configuration: "Release");
        var failed = await RunAsync(pass + "[Fact] public void F() => Assert.Fail(\"why\");");
        var skipped = await RunAsync("[Fact(Skip = \"later\")] public void S() { }");

        Assert.Equal(ProjectRunStatus.Passed, passed.Status);
        Assert.Equal(new TestCounts(2, 1, 0, 1), passed.Counts);
        Assert.Contains("Release", passed.Output);
        Assert.Equal(ProjectRunStatus.TestsFailed, failed.Status);
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal(new TestCounts(3, 1, 1, 1), failed.Counts);
        Assert.Equal(new TestResult("N.T.F", "N.T", TestResultStatus.Failed, "why"), failed.Tests[0]);
        Assert.Equal(ProjectRunStatus.Passed, skipped.Status);
    }
}

public sealed class TestRunnerClassTests : TestRunnerTests
{
    // The members end the class T, so that the file has more classes.
    private const string ThreeClasses = "[Fact] public void P() { } } public class TLonger { [Fact] public void F() => Assert.Fail(); } public abstract class Base { [Fact] public void Shared() { } } public class Derived : Base {";

    [Fact]
    public async Task A_filter_starts_only_the_planned_classes()
    {
        var run = await RunAsync(ThreeClasses, classes: ["N.T", "N.Derived"]);

        Assert.Equal(ProjectRunStatus.Passed, run.Status);
        Assert.Equal(["N.Derived", "N.T"], run.Tests.Select(test => test.ClassName).Order());
    }

    [Fact]
    public async Task A_planned_class_without_a_result_is_a_failed_runner()
    {
        var one = await RunAsync(ThreeClasses, classes: ["N.T", "N.Base"]);
        var all = await RunAsync(ThreeClasses, classes: ["N.Base"]);

        Assert.Equal(ProjectRunStatus.RunnerFailed, one.Status);
        Assert.Contains("N.Base", one.Message);
        Assert.Equal((ProjectRunStatus.RunnerFailed, 0), (all.Status, all.ExitCode));
    }
}

public sealed class TestRunnerFailureTests : TestRunnerTests
{
    [Fact]
    public async Task A_failed_build_names_its_errors_and_has_no_count()
    {
        var run = await RunAsync("int x = \"a\";");

        Assert.Equal(ProjectRunStatus.BuildFailed, run.Status);
        Assert.Contains("CS0029", run.Message);
        Assert.Null(run.Counts);
    }

    [Fact]
    public async Task A_project_without_a_test_is_a_failed_runner()
    {
        var run = await RunAsync("");

        Assert.Equal(ProjectRunStatus.RunnerFailed, run.Status);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("no test", run.Message);
    }

    [Fact]
    public async Task A_missing_result_of_a_target_framework_is_a_failed_runner()
    {
        var run = await RunAsync("[Fact] public void P() { }", frameworks: 2);

        Assert.Equal(ProjectRunStatus.RunnerFailed, run.Status);
        Assert.Contains("1 of 2", run.Message);
    }
}

public sealed class TestRunnerStopTests : TestRunnerTests
{
    [Fact]
    public async Task A_test_host_that_ends_too_early_is_not_only_a_failed_test()
    {
        // VSTest writes the first results before the end of the host, so the file has failed tests and looks complete.
        var run = await RunAsync("""
            [Theory] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
            [InlineData(7)] [InlineData(8)] [InlineData(9)] [InlineData(10)] [InlineData(11)] [InlineData(12)]
            public void F(int i) { if (i == 12) { Thread.Sleep(2500); Environment.FailFast("stop"); } Assert.Equal(0, i); }
            """);

        Assert.Equal(ProjectRunStatus.RunnerFailed, run.Status);
        Assert.NotEqual(0, run.Counts!.Failed);
    }

    [Fact]
    public async Task A_time_limit_ends_the_tests()
    {
        await RunAsync("[Fact] public void P() { }");
        var run = await RunAsync("[Fact] public void P() => Thread.Sleep(60000);", TimeSpan.FromSeconds(8));

        Assert.Equal(ProjectRunStatus.TimedOut, run.Status);
        Assert.Null(run.ExitCode);
        Assert.InRange(run.Duration, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(20));
    }
}
