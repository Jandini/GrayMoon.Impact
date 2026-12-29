using System.Xml;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Running;

public sealed class ResultFileTests : IDisposable
{
    private const string Start = """<?xml version="1.0"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">""";
    private const string OneTest = Start + """<Results><UnitTestResult testId="1" testName="A" outcome="Passed" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" /></ResultSummary></TestRun>""";

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("<TestRun>")]
    [InlineData("<TestRun />")]
    [InlineData(Start + "<Results /></TestRun>")]
    public void A_damaged_file_is_an_error(string text) =>
        Assert.Throws<XmlException>(() => ResultFile.Read(_folder.Write("r.trx", text)));

    [Theory]
    [InlineData("Passed", TestResultStatus.Passed)]
    [InlineData("NotExecuted", TestResultStatus.Skipped)]
    [InlineData("Timeout", TestResultStatus.Failed)]
    [InlineData("SomethingNew", TestResultStatus.Failed)]
    [InlineData("PassedButRunAborted", TestResultStatus.Failed)]
    [InlineData("Warning", TestResultStatus.Failed)]
    public void Only_a_known_result_is_not_a_failure(string outcome, TestResultStatus status) =>
        Assert.Equal(status, Assert.Single(ResultFile.Read(_folder.Write("r.trx", OneTest.Replace("\"Passed\"", $"\"{outcome}\""))).Tests).Status);

    [Theory]
    [InlineData("Completed", "2")]
    [InlineData("Aborted", "1")]
    [InlineData("Warning", "1")]
    public async Task An_incomplete_summary_never_passes(string outcome, string total)
    {
        var project = new Project("t/T.csproj", new HashSet<string>(), [], true, false);
        var file = OneTest.Replace("outcome=\"Completed\"", $"outcome=\"{outcome}\"")
            .Replace("total=\"1\"", $"total=\"{total}\"");
        var run = await new TestRunner(new AnswerGate(0, file)).RunAsync(_folder.Path, project, null, null, default);
        Assert.Equal(ProjectRunStatus.RunnerFailed, run.Status);
    }

    [Theory]
    [InlineData(0, "damaged", ProjectRunStatus.RunnerFailed)]
    [InlineData(0, null, ProjectRunStatus.RunnerFailed)]
    [InlineData(1, null, ProjectRunStatus.RunnerFailed)]
    [InlineData(1, OneTest, ProjectRunStatus.RunnerFailed)]
    [InlineData(0, OneTest, ProjectRunStatus.Passed)]
    public async Task The_exit_code_and_the_file_must_agree(int exitCode, string? file, ProjectRunStatus status)
    {
        var project = new Project("t/T.csproj", new HashSet<string>(), [], true, false);

        var run = await new TestRunner(new AnswerGate(exitCode, file)).RunAsync(_folder.Path, project, null, null, default);

        Assert.Equal(status, run.Status);
    }

    /// <summary>Answers as "dotnet test" does, with a given result file.</summary>
    private sealed class AnswerGate(int exitCode, string? file) : IProcessGate
    {
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
        {
            var folder = request.Arguments[request.Arguments.ToList().IndexOf("--results-directory") + 1];
            if (file is not null)
                File.WriteAllText(Path.Combine(folder, "result.trx"), file);
            return Task.FromResult(new ProcessResult(exitCode, "", "", TimedOut: false, OutputComplete: true));
        }
    }
}
