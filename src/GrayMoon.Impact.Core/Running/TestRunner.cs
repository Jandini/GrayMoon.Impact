using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Running;

/// <summary>Starts the tests of one project with "dotnet test" and VSTest, with the normal restore and build.</summary>
public sealed partial class TestRunner(IProcessGate gate)
{
    private const int MaxMessageLines = 10;

    public async Task<ProjectRun> RunAsync(string root, Project project, string? configuration, TimeSpan? timeout, CancellationToken cancellationToken, MethodSelection? selection = null)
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

            if (selection is not null)
            {
                if (!selection.RequiresBuild) arguments.AddRange(["--no-build", "--no-restore"]);
                if (selection.Filter.Length <= 15000)
                    arguments.AddRange(["--filter", selection.Filter]);
                else
                {
                    var settings = await FilterSettings.CreateAsync(gate, root, project, configuration, selection.Filter,
                        results.FullName, timeout, cancellationToken).ConfigureAwait(false);
                    arguments.AddRange(["--settings", settings]);
                }
            }

            var result = await gate.RunAsync(DotnetCommand.Create(root, timeout, arguments), cancellationToken).ConfigureAwait(false);
            var run = Evaluate(project, result, results.FullName, timeout, clock.Elapsed);
            PreserveResults(project, results.FullName);
            return selection is null ? run : VerifySelection(run, selection);
        }
        finally
        {
            Delete(results);
        }
    }

    internal static ProjectRun VerifySelection(ProjectRun run, MethodSelection selection)
    {
        if (run.Status is not (ProjectRunStatus.Passed or ProjectRunStatus.TestsFailed)) return run;
        var actual = run.Tests.Where(test => test.ClassName is not null && test.MethodName is not null)
            .GroupBy(test => TestIdentity.Method(test)!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var missing = selection.Methods.Where(pair => actual.GetValueOrDefault(pair.Key) < pair.Value).Select(pair => pair.Key).ToArray();
        if (missing.Length == 0) return run;
        return run with
        {
            Status = ProjectRunStatus.RunnerFailed,
            Message = "Filtered execution did not return all expected test identities: " + string.Join(", ", missing.Take(10)),
        };
    }

    internal static ProjectRun Evaluate(Project project, ProcessResult result, string folder, TimeSpan? timeout, TimeSpan duration)
    {
        var output = result.Output + result.Error;
        var tests = new List<TestResult>();
        string? message = null;
        var files = Directory.GetFiles(folder, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        var runIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            try
            {
                var file = ResultFile.Read(path);
                tests.AddRange(file.Tests);
                if (file.RunId is { } id && !runIds.Add(id))
                    message ??= "Duplicate test run identity in the result files.";
                message ??= file.RunnerErrors.Count > 0 ? FirstLines(file.RunnerErrors[0])
                    : file.Tests.Count == 0 ? "A result file contains no test."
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

        if (files.Count != project.TestFrameworkCount)
            message ??= $"'dotnet test' gave {files.Count} of {project.TestFrameworkCount} result files, one for each target framework.";
        if (!result.OutputComplete)
            message ??= "The test runner output was incomplete.";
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

    // Opt-in diagnostic artifacts, outside the checkout. Preserve actual TRX
    // rows rather than treating the requested filter as executed evidence.
    internal static void PreserveResults(Project project, string folder)
    {
        var destination = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_EXECUTION_EVIDENCE");
        if (string.IsNullOrWhiteSpace(destination)) return;
        try
        {
            var target = Path.Combine(Path.GetFullPath(destination), Path.GetFileNameWithoutExtension(project.Path) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(target);
            foreach (var path in Directory.GetFiles(folder, "*.trx", SearchOption.AllDirectories))
                File.Copy(path, Path.Combine(target, Path.GetFileName(path)), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A diagnostic failure cannot mask a test result.
        }
    }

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
