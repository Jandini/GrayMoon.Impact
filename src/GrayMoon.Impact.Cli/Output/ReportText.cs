using System.Globalization;

namespace GrayMoon.Impact.Cli.Output;

internal enum LineStyle
{
    Normal,
    Heading,
    Dim,
    Good,
    Warning,
    Bad,
}

internal readonly record struct ReportLine(string Text, LineStyle Style = LineStyle.Normal);

/// <summary>The text of the document for a person. "rich" only adds colors to it.</summary>
internal static class ReportText
{
    public static IEnumerable<ReportLine> Create(ReportDocument report, bool quiet, bool verbose)
    {
        yield return new($"gm-impact {report.ToolVersion} {report.Command}", LineStyle.Heading);
        foreach (var line in report.Checks is { } checks ? Checks(checks, quiet) : Header(report))
            yield return line;

        if (!quiet)
        {
            foreach (var line in Files(report, verbose))
                yield return line;
        }

        if (report.Reasons.Count > 0)
        {
            yield return new("");
            yield return new("The plan has the full suite, because:", LineStyle.Heading);
            foreach (var reason in report.Reasons)
                yield return new($"  {reason.Code}{(reason.Path is null ? "" : $": {reason.Path}")}");
        }

        if (!quiet && report.Projects.Count > 0)
        {
            yield return new("");
            yield return new($"Plan: {report.Projects.Count} of {report.ProjectScope!.TestProjects} test projects", LineStyle.Heading);
            foreach (var line in report.ClassLevel is { } level ? Classes(level, verbose) : report.Projects.Select(project => new ReportLine($"  {project}")))
                yield return line;
        }

        foreach (var line in Execution(report, quiet, verbose).Concat(Shadow(report)).Concat(Diagnostics(report)))
            yield return line;

        yield return new("");
        yield return new($"Result: {Result(report)}", report.ExitCode == 0 ? LineStyle.Good : LineStyle.Bad);
    }

    private static IEnumerable<ReportLine> Checks(IReadOnlyList<CheckDocument> checks, bool quiet) => checks
        .Where(check => !quiet || check.Status is "warning" or "failed")
        .Select(check => new ReportLine($"  {check.Status.ToUpperInvariant(),-8} {check.Name,-11} {check.Message}", check.Status switch
        {
            "ok" => LineStyle.Good,
            "warning" => LineStyle.Warning,
            "failed" => LineStyle.Bad,
            _ => LineStyle.Dim,
        }));

    private static IEnumerable<ReportLine> Header(ReportDocument report)
    {
        if (report.Comparison is { } comparison)
        {
            yield return new($"Base:   {comparison.Base}{(comparison.MergeBase ? " (merge base)" : "")}");
            yield return new(comparison.Target == "commit" ? $"Target: {comparison.Head}" : $"Target: working tree at {comparison.Head}");
        }
        else if (report.FullSuite)
        {
            yield return new("Base:   none, because --all selects the full suite");
            yield return new("Target: working tree");
        }

        yield return new($"Level:  {report.Level}{(report.ClassLevel is null ? "" : " (experimental)")}");
        if (report.ClassLevel is { } level)
        {
            yield return new("        This level can miss an affected test without a sign. Run the full suite before a merge.", LineStyle.Warning);
            if (report.Provider is not null)
                yield return new($"Index:  {report.Provider}{(level.IndexUpdated ? ". The command updated the provider index" : "")}");
            if (level.Message is not null)
                yield return new($"        No class selection: {level.Message}", LineStyle.Warning);
        }

        if (report.ProjectScope is { } scope)
        {
            var solution = scope.Solution is null ? "" : $" of {scope.Solution}, and {scope.OtherProjects} other projects that are not in it";
            yield return new($"Scope:  {scope.Projects} projects with {scope.TestProjects} test projects{solution}");
        }
    }

    private static IEnumerable<ReportLine> Classes(ClassLevelDocument level, bool verbose)
    {
        foreach (var project in level.Projects)
        {
            var reason = project.Reason is null ? "" : $" ({project.Reason}{(project.ReasonPath is null ? "" : $": {project.ReasonPath}")})";
            yield return new($"  {project.Project}: {(project.Classes is null ? $"whole project{reason}" : $"{project.Classes.Count} classes")}");
            if (!verbose)
                continue;
            foreach (var name in project.Classes ?? [])
                yield return new($"    {name}", LineStyle.Dim);
        }
    }

    private static IEnumerable<ReportLine> Files(ReportDocument report, bool verbose)
    {
        if (report.ChangedFiles.Count == 0)
            yield break;

        yield return new("");
        yield return new($"Changed files: {report.ChangedFiles.Count}", LineStyle.Heading);
        foreach (var file in report.ChangedFiles)
        {
            var effect = file.Effect switch
            {
                "tests" => $"selects {file.TestProjects.Count} test projects",
                "noTests" => "no test project refers to its project",
                "inert" => "inert, selects no test",
                _ => $"selects the full suite ({file.Reason})",
            };
            yield return new($"  {file.Change,-8} {file.Path}: {effect}", file.Effect is "inert" or "noTests" ? LineStyle.Dim : LineStyle.Normal);
            if (verbose && file.Owners.Count > 0)
                yield return new($"           owners: {string.Join(", ", file.Owners)}", LineStyle.Dim);
        }
    }

    private static IEnumerable<ReportLine> Execution(ReportDocument report, bool quiet, bool verbose)
    {
        if (report.Execution is not { } execution)
            yield break;

        if (!quiet || execution.Projects.Any(project => project.Status != "passed"))
        {
            yield return new("");
            yield return new("Tests", LineStyle.Heading);
        }

        for (var index = 0; index < execution.Projects.Count; index++)
        {
            var project = execution.Projects[index];
            var passed = project.Status == "passed";
            if (quiet && passed)
                continue;

            yield return new($"  {Summary(project)}", passed ? LineStyle.Good : LineStyle.Bad);
            foreach (var line in Lines(project.Message, 4))
                yield return new(line);
            foreach (var test in project.FailedTests)
            {
                yield return new($"    FAILED {test.Name}", LineStyle.Bad);
                foreach (var line in Lines(test.Message, 6))
                    yield return new(line);
            }

            if (verbose)
            {
                foreach (var line in Lines(report.RunOutputs[index], 4))
                    yield return new(line, LineStyle.Dim);
            }
        }
    }

    private static IEnumerable<ReportLine> Shadow(ReportDocument report)
    {
        if (report.Execution is not { MissedTests: { } missed } execution)
            yield break;

        var failed = execution.Projects.SelectMany(project => project.FailedTests).ToList();
        var unknown = failed.Count(test => test.Verdict == "unknown");
        yield return new("");
        yield return new($"Shadow run: {failed.Count} failed tests: {failed.Count - missed.Count - unknown} included, {missed.Count} missed, {unknown} unknown", LineStyle.Heading);
        foreach (var test in missed)
            yield return new($"  MISSED {test.Project}: {test.Name}", LineStyle.Bad);
        foreach (var project in execution.Projects.Where(project => !project.InPlan && project.Status is not ("passed" or "testsFailed")))
            yield return new($"  MISSED {project.Path}: the project gave no complete result and is not in the plan", LineStyle.Bad);
        if (missed.Count == 0)
            yield return new("  This does not prove that the selection is complete.");
    }

    public static string Summary(ProjectRunDocument project)
    {
        var label = project.Status switch
        {
            "passed" => "PASSED",
            "testsFailed" => "TESTS FAILED",
            "buildFailed" => "BUILD FAILED",
            "timedOut" => "TIME LIMIT",
            _ => "RUNNER FAILED",
        };
        var counts = project.Counts is null ? "" : $" ({Counts(project.Counts)})";
        return string.Create(CultureInfo.InvariantCulture, $"{label} {project.Path}{counts} in {project.DurationMs / 1000.0:0.0} s");
    }

    private static IEnumerable<ReportLine> Diagnostics(ReportDocument report)
    {
        var warnings = report.Diagnostics.Where(diagnostic => diagnostic.Severity == "warning").ToList();
        if (warnings.Count > 0)
        {
            yield return new("");
            yield return new($"Warnings: {warnings.Count}", LineStyle.Heading);
            foreach (var warning in warnings)
                yield return new($"  {warning.Code} {warning.Path}: {warning.Message}", LineStyle.Warning);
        }

        foreach (var error in report.Diagnostics.Where(diagnostic => diagnostic.Severity == "error"))
        {
            yield return new("");
            yield return new($"Error: {error.Message}", LineStyle.Bad);
        }
    }

    private static string Result(ReportDocument report)
    {
        var tests = report.Execution?.Counts is { } counts ? $" {Counts(counts)}." : "";
        return report.Outcome switch
        {
            "ready" => "Each prerequisite is there. Nothing changed.",
            "planned" => $"The plan is ready. No test started.{(report.Diagnostics.Any(diagnostic => diagnostic.Code == Core.WarningCodes.ProjectNotRestored) ? " It can be incomplete, because some projects have no restore." : "")}",
            "noChange" => "There is no change. No test started.",
            "noAffectedTests" => "The change affects no test. No test started.",
            "noTestProjects" => "The project scope has no test project. No test started.",
            "passed" => $"{(report.Execution?.MissedTests is null ? "All planned tests" : "All tests of the full suite")} passed.{tests}",
            "testsFailed" => $"Tests failed.{tests}",
            "buildOrRunnerFailed" => $"A restore, a build or the runner failed.{tests}",
            "prerequisiteMissing" => report.Checks is null ? "A prerequisite is missing, or the comparison is not possible. No test started." : "A prerequisite is missing.",
            "analysisFailed" => report.Checks is null ? "The analysis failed, so there is no safe plan. No test started." : "The tool cannot read the projects.",
            "cancelled" => $"The command was cancelled. The results are not complete.{tests}",
            _ => report.Outcome,
        };
    }

    private static string Counts(CountsDocument counts) =>
        $"{counts.Total} tests: {counts.Passed} passed, {counts.Failed} failed, {counts.Skipped} skipped";

    private static IEnumerable<string> Lines(string? text, int indent) =>
        text is null ? [] : text.TrimEnd().Split('\n').Select(line => new string(' ', indent) + line);
}
