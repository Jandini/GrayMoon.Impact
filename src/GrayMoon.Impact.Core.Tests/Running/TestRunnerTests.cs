using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Running;

/// <summary>Starts real test projects. One restored project serves each case, because a restore takes the most time.</summary>
public abstract class TestRunnerTests : IDisposable
{
    private readonly TempFolder _folder = new();

    protected TestRunnerTests() => _folder.Write("t/T.csproj", Library(XunitOnVsTest));

    public void Dispose() => _folder.Dispose();

    private protected Task<ProjectRun> RunAsync(string members, TimeSpan? timeout = null, int frameworks = 1, string? configuration = null, IProcessGate? gate = null, MethodSelection? selection = null)
    {
        _folder.Write("t/T.cs", $"using System; using System.Threading; using Xunit; namespace N; public class T {{ {members} }}");
        var project = new Project("t/T.csproj", new HashSet<string>(), [], IsTestProject: true, UsesMtp: false) { TestFrameworkCount = frameworks };
        return new TestRunner(gate ?? new ProcessGate()).RunAsync(_folder.Path, project, configuration, timeout, default, selection);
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
        var failedTest = Assert.Single(failed.Tests, test => test.Status == TestResultStatus.Failed);
        Assert.NotNull(failedTest.CaseId);
        Assert.NotEqual(Guid.Empty, failedTest.CaseId.Value);
        Assert.Equal(new TestResult("N.T.F", "N.T", TestResultStatus.Failed, "why")
            { MethodName = "F", CaseId = failedTest.CaseId }, failedTest);
        Assert.All(failed.Tests, test =>
        {
            Assert.NotNull(test.CaseId);
            Assert.NotEqual(Guid.Empty, test.CaseId.Value);
        });
        Assert.Equal(failed.Tests.Count, failed.Tests.Select(test => test.CaseId).Distinct().Count());
        Assert.Equal(ProjectRunStatus.Passed, skipped.Status);
    }
}

public sealed class LargeFilterTests : TestRunnerTests
{
    [Fact]
    public async Task A_large_filter_runs_only_selected_methods_in_one_test_host()
    {
        var names = Enumerable.Range(0, 250).Select(i => "M" + i.ToString("D3") + new string('X', 60)).ToArray();
        var methods = names.ToDictionary(name => "N.T." + name, _ => 1, StringComparer.Ordinal);
        var filter = string.Join('|', methods.Keys.Select(name => "FullyQualifiedName=" + name));
        Assert.True(filter.Length > 15000);
        var selection = new MethodSelection(filter, methods, methods.Count + 1) { RequiresBuild = true };
        var source = string.Join("\n", names.Select(name => "[Fact] public void " + name + "() { }")) +
            "[Fact] public void Excluded() => Assert.Fail(\"The filter was ignored.\");";
        var result = await RunAsync(source, selection: selection);
        Assert.True(result.Status == ProjectRunStatus.Passed, result.Message + "\n" + result.Output);
        Assert.Equal(new TestCounts(names.Length, names.Length, 0, 0), result.Counts);
        Assert.All(result.Tests, test => Assert.True(selection.Contains(test.ClassName, test.MethodName)));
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
