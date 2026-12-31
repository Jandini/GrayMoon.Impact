using System.Text.Json;
using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Indexing;
using Spectre.Console;

namespace GrayMoon.Impact.Cli.Output;

/// <summary>Writes the report to stdout in one format, and the progress to stderr.</summary>
internal sealed class CliOutput(CliEnvironment environment, OutputFormat format, bool quiet, bool verbose, bool noColor)
{
    public Task<T> TrackAsync<T>(Func<IProgressObserver?, Task<T>> action)
    {
        if (quiet)
            return action(null);
        if (format != OutputFormat.Rich || !environment.IsErrorInteractive)
            return action(new Progress(text => environment.Error.WriteLine(text)));

        var display = new IndexProgressDisplay(environment, IndexProgressMode.Auto, noColor, "Impact run");
        return display.TrackAsync((_, observe) => action(new RunProgress(observe!)));
    }

    public void Write(ReportDocument report)
    {
        if (format == OutputFormat.Json)
        {
            environment.Out.WriteLine(JsonSerializer.Serialize(report, ReportJsonContext.Default.ReportDocument));
            return;
        }

        var lines = ReportText.Create(report, quiet, verbose);
        if (format == OutputFormat.Plain)
        {
            foreach (var line in lines)
                environment.Out.WriteLine(line.Text);
            return;
        }

        var console = CreateConsole(environment.Out, environment.IsOutputInteractive);
        foreach (var line in lines)
            console.WriteLine(line.Text, Style(line.Style));
    }

    private IAnsiConsole CreateConsole(TextWriter writer, bool isInteractive)
    {
        var console = AnsiConsole.Create(CreateSettings(writer, isInteractive));
        // A file has no width, so its lines must not break at the default width of 80 characters.
        if (!isInteractive)
            console.Profile.Width = short.MaxValue;
        return console;
    }

    private AnsiConsoleSettings CreateSettings(TextWriter writer, bool isInteractive) => new()
    {
        Out = new AnsiConsoleOutput(writer),
        // A person can ask for "rich" in a file or in CI, and then it must not change to plain text.
        Ansi = isInteractive ? AnsiSupport.Detect : AnsiSupport.Yes,
        ColorSystem = noColor ? ColorSystemSupport.NoColors : isInteractive ? ColorSystemSupport.Detect : ColorSystemSupport.Standard,
        Interactive = isInteractive ? InteractionSupport.Yes : InteractionSupport.No,
    };

    private static Style Style(LineStyle style) => style switch
    {
        LineStyle.Heading => new Style(decoration: Decoration.Bold),
        LineStyle.Dim => new Style(Color.Grey),
        LineStyle.Good => new Style(Color.Green),
        LineStyle.Warning => new Style(Color.Yellow),
        LineStyle.Bad => new Style(Color.Red),
        _ => Spectre.Console.Style.Plain,
    };

    private sealed class RunProgress(Action<IndexRecordingProgress> observe) : IProgressObserver
    {
        private int _number, _count, _completed, _failed;
        private string? _project;
        public void AnalysisStarted() => observe(new(IndexRecordingPhase.Discovering));
        public void ProjectStarted(string path, int number, int count)
        {
            _number = number; _count = count; _project = path;
            RecordingProgress(new(IndexRecordingPhase.ExecutingTests) { Project = path });
        }
        public void RecordingProgress(IndexRecordingProgress progress) => observe(progress with
        {
            Project = progress.Project ?? _project, ProjectNumber = _number, ProjectCount = _count,
            RecordedProjects = _completed, FailedProjects = _failed,
        });
        public void ProjectEnded(ProjectRun run)
        {
            if (run.Status == ProjectRunStatus.Passed) _completed++; else _failed++;
            RecordingProgress(new(run.Status == ProjectRunStatus.Passed ? IndexRecordingPhase.ProjectCompleted : IndexRecordingPhase.ProjectFailed)
            { Project = run.Path, Detail = run.Counts is { } counts ? $"{counts.Passed:N0} passed / {counts.Failed:N0} failed / {counts.Skipped:N0} skipped" : null });
        }
        public void SynchronizationStarted() => observe(new(IndexRecordingPhase.WritingIndex)
        { ProjectCount = _count, RecordedProjects = _completed, FailedProjects = _failed });
    }

    private sealed class Progress(Action<string> show) : IProgressObserver
    {
        public void AnalysisStarted() => show("Reading the change and the projects");

        public void ProjectStarted(string path, int number, int count) => show($"Testing {number} of {count}: {TextCleaner.Clean(path)}");

        public void ProjectEnded(ProjectRun run) =>
            show($"Ended: {TextCleaner.Clean(run.Path)}: {ReportDocumentFactory.Name(run.Status)}");
    }
}
