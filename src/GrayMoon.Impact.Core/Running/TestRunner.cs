using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Running;

/// <summary>Starts the tests of one project with "dotnet test" and VSTest, with the normal restore and build.</summary>
public sealed partial class TestRunner(IProcessGate gate)
{
    private const int MaxMessageLines = 10;

    /// <param name="classes">The classes to start, or null for the whole project.</param>
    public async Task<ProjectRun> RunAsync(string root, Project project, IReadOnlyList<string>? classes, string? configuration, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var results = Directory.CreateTempSubdirectory("gm-impact-");
        try
        {
            List<string> arguments =
            [
                "test", RepoPath.ToFull(root, project.Path), "--nologo",
                "--results-directory", results.FullName, "--logger", "trx;LogFilePrefix=result",
            ];
            if (configuration is not null)
                arguments.AddRange(["--configuration", configuration]);
            if (classes is not null)
                arguments.AddRange(["--filter", ClassFilter.Create(classes)]);

            var result = await gate.RunAsync(DotnetCommand.Create(root, timeout, arguments), cancellationToken).ConfigureAwait(false);
            return Evaluate(project, classes ?? [], result, results.FullName, timeout, clock.Elapsed);
        }
        finally
        {
            Delete(results);
        }
    }

    private static ProjectRun Evaluate(Project project, IReadOnlyList<string> classes, ProcessResult result, string folder, TimeSpan? timeout, TimeSpan duration)
    {
        var output = result.Output + result.Error;
        var tests = new List<TestResult>();
        string? message = null;
        var files = Directory.GetFiles(folder, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        foreach (var path in files)
        {
            try
            {
                var file = ResultFile.Read(path);
                tests.AddRange(file.Tests);
                message ??= file.RunnerErrors.Count > 0 ? FirstLines(file.RunnerErrors[0])
                    : file.Tests.Count == 0 ? "A result file contains no test."
                    : classes.Except(file.Tests.Select(test => test.ClassName)).FirstOrDefault() is { } missing ? $"A result file contains no test of the planned class {missing}."
                    : null;
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                message ??= $"A result file is damaged: {ex.Message}";
            }
        }

        tests.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        var failed = tests.Count(test => test.Status == TestResultStatus.Failed);
        var skipped = tests.Count(test => test.Status == TestResultStatus.Skipped);
        var counts = files.Count == 0 ? null : new TestCounts(tests.Count, tests.Count - failed - skipped, failed, skipped);

        ProjectRun Create(ProjectRunStatus status, string? text) =>
            new(project.Path, status, result.TimedOut ? null : result.ExitCode, counts, tests, text, duration, output);

        if (result.TimedOut)
            return Create(ProjectRunStatus.TimedOut, $"The tests reached the time limit of {timeout!.Value.TotalSeconds:0.###} s.");
        if (files.Count == 0 && result.ExitCode != 0)
        {
            var errors = BuildErrors(output);
            return errors.Count > 0
                ? Create(ProjectRunStatus.BuildFailed, string.Join('\n', errors))
                : Create(ProjectRunStatus.RunnerFailed, $"'dotnet test' ended with exit code {result.ExitCode} and gave no result file. {DotnetCommand.LastLines(result)}");
        }

        if (files.Count < project.TestFrameworkCount)
            message ??= $"'dotnet test' gave {files.Count} of {project.TestFrameworkCount} result files, one for each target framework.";
        // Another part of the run failed, for example the cleanup after the last test.
        if (result.ExitCode != 0 && failed == 0)
            message ??= $"'dotnet test' ended with exit code {result.ExitCode}, but no test failed. {DotnetCommand.LastLines(result)}";

        return message is not null ? Create(ProjectRunStatus.RunnerFailed, message)
            : failed > 0 ? Create(ProjectRunStatus.TestsFailed, null)
            : Create(ProjectRunStatus.Passed, null);
    }

    /// <summary>MSBuild and the compilers do not translate the word "error" or the code in this form.</summary>
    private static List<string> BuildErrors(string output) =>
        [.. output.Split('\n').Select(line => line.Trim()).Where(line => BuildError().IsMatch(line)).Distinct().Take(MaxMessageLines)];

    private static string FirstLines(string text) => string.Join('\n', text.Split('\n').Select(line => line.TrimEnd()).Take(3));

    private static void Delete(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A program that just stopped can hold a file for a moment. The folder is in the temporary folder of the system.
        }
    }

    [GeneratedRegex(@"(^|[\s:])error [A-Za-z]+\d+\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex BuildError();
}
