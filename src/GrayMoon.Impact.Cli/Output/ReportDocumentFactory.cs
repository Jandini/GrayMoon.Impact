using System.Text.Json;
using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Doctor;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;
using static GrayMoon.Impact.Cli.Output.TextCleaner;

namespace GrayMoon.Impact.Cli.Output;

/// <summary>Creates the document. All text from the repository and from other programs is clean after this.</summary>
internal static class ReportDocumentFactory
{
    public static ReportDocument Create(string command, ImpactReport report)
    {
        var analysis = report.Analysis;
        var plan = analysis?.Plan;
        var diagnostics = (analysis?.Warnings ?? [])
            .Select(warning => new DiagnosticDocument("warning", warning.Code, Clean(warning.Path), Clean(warning.Message)));
        if (report.Error is not null)
            diagnostics = diagnostics.Append(new DiagnosticDocument("error", null, null, CleanLines(report.Error)));

        return new ReportDocument
        {
            ToolVersion = CliApplication.Version,
            Command = command,
            Outcome = Name(report.Outcome),
            ExitCode = (int)report.ExitCode,
            Comparison = analysis?.Changes?.Comparison is { } comparison
                ? new ComparisonDocument(comparison.Base, comparison.Head, comparison.TargetIsWorkingTree ? "workingTree" : "commit", comparison.UsesMergeBase)
                : null,
            ProjectScope = analysis?.Projects is { } graph
                ? new ScopeDocument(
                    report.Request.Analysis.Solution is { } solution ? Clean(RepoPath.FromFull(analysis.Root, solution) ?? solution) : null,
                    graph.Projects.Count,
                    graph.Projects.Count(project => project.IsTestProject),
                    graph.OtherProjectFiles.Count)
                : null,
            ChangedFiles = [.. (plan?.Files ?? []).Select(file => new ChangedFileDocument(
                Clean(file.File.Path), Name(file.File.Kind), Name(file.Effect), file.ReasonCode, CleanAll(file.Owners), CleanAll(file.TestProjects)))],
            FullSuite = plan?.IsFullSuite ?? false,
            Reasons = [.. (plan?.FullSuiteReasons ?? []).Select(reason => new ReasonDocument(reason.Code, reason.Path is null ? null : Clean(reason.Path)))],
            Projects = CleanAll((plan?.Projects ?? []).Select(project => project.Path)),
            Level = report.Request.Analysis.ClassLevel ? CliOptions.ClassLevel : CliOptions.ProjectLevel,
            Provider = plan?.Classes?.ProviderVersion is { } version ? $"codegraph {Clean(version)}" : null,
            ClassLevel = plan?.Classes is { } classes
                ? new ClassLevelDocument(true, classes.IndexUpdated, classes.ProviderMessage is null ? null : CleanLines(classes.ProviderMessage), [.. classes.Decisions.Select(decision =>
                    new ProjectClassesDocument(Clean(decision.Project), decision.Classes is null ? null : CleanAll(decision.Classes), decision.ReasonCode, decision.Path is null ? null : Clean(decision.Path)))])
                : null,
            Execution = report.Runs is null ? null : Create(report.Runs, plan!, report.Request.Mode == ImpactMode.Shadow),
            Diagnostics = [.. diagnostics],
            TimingsMs = new TimingsDocument((long)report.AnalysisTime.TotalMilliseconds, (long?)report.TestTime?.TotalMilliseconds),
            RunOutputs = [.. (report.Runs ?? []).Select(run => CleanLines(run.Output))],
        };
    }

    public static ReportDocument Create(DoctorReport report, TimeSpan time) => new()
    {
        ToolVersion = CliApplication.Version,
        Command = "doctor",
        Outcome = Name(report.Outcome),
        ExitCode = (int)report.ExitCode,
        Checks = [.. report.Checks.Select(check => new CheckDocument(check.Name, Name(check.Status), CleanLines(check.Message)))],
        TimingsMs = new TimingsDocument((long)time.TotalMilliseconds, null),
    };

    /// <summary>The name of a value in the document, for example "testsFailed".</summary>
    public static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static ExecutionDocument Create(IReadOnlyList<ProjectRun> runs, TestPlan plan, bool isShadow)
    {
        var counts = runs.Select(run => run.Counts).OfType<TestCounts>().ToList();
        return new ExecutionDocument(
            counts.Count == 0 ? null : Create(counts.Aggregate((left, right) => left + right)),
            isShadow
                ? [.. runs.SelectMany(run => Failed(run)
                    .Where(test => ShadowComparison.Compare(plan, run, test) == ShadowVerdict.Missed)
                    .Select(test => new MissedTestDocument(Clean(run.Path), test.ClassName is null ? null : Clean(test.ClassName), Clean(test.Name))))]
                : null,
            [.. runs.Select(run => new ProjectRunDocument(
                Clean(run.Path),
                ShadowComparison.Contains(plan, run),
                Name(run.Status),
                run.ExitCode,
                run.Counts is null ? null : Create(run.Counts),
                [.. Failed(run).Select(test => new FailedTestDocument(
                    Clean(test.Name), test.ClassName is null ? null : Clean(test.ClassName), test.Message is null ? null : CleanLines(test.Message),
                    isShadow ? Name(ShadowComparison.Compare(plan, run, test)) : null))],
                run.Message is null ? null : CleanLines(run.Message),
                (long)run.Duration.TotalMilliseconds))]);
    }

    private static IEnumerable<TestResult> Failed(ProjectRun run) => run.Tests.Where(test => test.Status == TestResultStatus.Failed);

    private static CountsDocument Create(TestCounts counts) => new(counts.Total, counts.Passed, counts.Failed, counts.Skipped);

    private static List<string> CleanAll(IEnumerable<string> texts) => [.. texts.Select(Clean)];
}
