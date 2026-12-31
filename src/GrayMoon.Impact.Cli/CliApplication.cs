using System.CommandLine;
using System.CommandLine.Invocation;
using System.Diagnostics;
using System.Reflection;
using GrayMoon.Impact.Cli.Output;
using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Doctor;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Cli;

internal sealed class CliApplication(CliEnvironment environment)
{
    private readonly CliOptions _options = new();

    /// <summary>The version without the commit that the build adds.</summary>
    public static string Version { get; } =
        typeof(CliApplication).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public async Task<int> RunAsync(string[] arguments, CancellationToken cancellationToken)
    {
        // Without this setting, "--base @{upstream}" would read a file with the name "{upstream}".
        var parsed = CreateCommand().Parse(arguments, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (parsed.Errors.Count > 0)
        {
            foreach (var error in parsed.Errors)
                environment.Error.WriteLine(TextCleaner.Clean(error.Message));
            environment.Error.WriteLine("Use --help to see the commands and options.");
            return (int)ImpactExitCode.CommandLine;
        }

        try
        {
            return await parsed.InvokeAsync(
                new InvocationConfiguration
                {
                    Output = environment.Out,
                    Error = environment.Error,
                    EnableDefaultExceptionHandler = false,
                    // Program.cs handles the signals, because the report must follow the stop of the child processes.
                    ProcessTerminationTimeout = null,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (ImpactException ex) when (ex.ExitCode == ImpactExitCode.CommandLine)
        {
            environment.Error.WriteLine(TextCleaner.Clean(ex.Message));
            return (int)ImpactExitCode.CommandLine;
        }
    }

    private RootCommand CreateCommand()
    {
        var root = new RootCommand("Selects and runs the .NET tests that a change can affect. A selection is not equal to the full suite: run the full suite before a merge.");

        root.Options.OfType<VersionOption>().Single().Action = new VersionAction();

        var analyze = new Command("analyze", "Shows the plan. It starts no build, no restore and no test.");
        _options.AddTo(
            analyze, _options.Path, _options.Solution, _options.Base, _options.Head, _options.MergeBase,
            _options.Indexed, _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        analyze.SetAction((result, token) => ExecuteAsync(result, "analyze", ImpactMode.Analyze, token));

        var run = new Command("run", "Runs the affected test projects with 'dotnet test' and VSTest. This executes code of the repository.");
        _options.AddTo(
            run, _options.Path, _options.Solution, _options.Base, _options.Head, _options.MergeBase, _options.All,
            _options.Shadow, _options.DryRun, _options.ExperimentalTestSelection, _options.Indexed, _options.Timeout, _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        run.SetAction((result, token) => ExecuteAsync(result, "run", result.GetValue(_options.Shadow) ? ImpactMode.Shadow : result.GetValue(_options.DryRun) ? ImpactMode.DryRun : ImpactMode.Run, token));

        root.Subcommands.Add(analyze);
        root.Subcommands.Add(run);

        var doctor = new Command("doctor", "Examines Git, the .NET SDK, the projects and the runner. It changes nothing and installs nothing.");
        _options.AddTo(
            doctor, _options.Path, _options.Solution, _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        doctor.SetAction(ExamineAsync);
        root.Subcommands.Add(doctor);
        var index = new Command("index", "Build and record a dependency index using isolated woven assemblies. Requires a clean checkout.");
        _options.AddTo(index, _options.Path, _options.Configuration, _options.IndexProgress, _options.NoProgress, _options.NoColor,
            _options.Resume, _options.Jobs, _options.Timeout);
        index.SetAction(IndexAsync);
        root.Subcommands.Add(index);
        var status = new Command("status", "Show the local recorded dependency index and its baseline.");
        _options.AddTo(status, _options.Path, _options.Configuration);
        status.SetAction(IndexStatusAsync);
        root.Subcommands.Add(status);
        return root;
    }

    private async Task<int> ExecuteAsync(ParseResult result, string command, ImpactMode mode, CancellationToken cancellationToken)
    {
        // An option that the command does not have gives its default value.
        var request = new ImpactRequest(
            mode,
            new AnalysisRequest(FullPath(result.GetValue(_options.Path) ?? "."))
            {
                Comparison = new ComparisonRequest(result.GetValue(_options.Base), result.GetValue(_options.Head), result.GetValue(_options.MergeBase)),
                All = result.GetValue(_options.All),
                Solution = result.GetValue(_options.Solution) is { } solution ? FullPath(solution) : null,
                Configuration = result.GetValue(_options.Configuration),
                AllowChanges = mode != ImpactMode.Analyze,
            })
        {
            Timeout = result.GetValue(_options.Timeout),
            IsCi = environment.IsCi,
            ExperimentalTestSelection = result.GetValue(_options.ExperimentalTestSelection),
            UseRecordedIndex = result.GetValue(_options.Indexed),
        };

        var output = CreateOutput(result);
        var report = await output.TrackAsync(
            observer => new ImpactPipeline(environment.Gate, observer).ExecuteAsync(request, cancellationToken)).ConfigureAwait(false);
        output.Write(ReportDocumentFactory.Create(command, report));
        return (int)report.ExitCode;
    }

    private async Task<int> IndexAsync(ParseResult result, CancellationToken token)
    {
        try
        {
            var mode = result.GetValue(_options.NoProgress) ? IndexProgressMode.None : result.GetValue(_options.IndexProgress);
            var display = new IndexProgressDisplay(environment, mode,
                result.GetValue(_options.NoColor) || environment.NoColor);
            var recorded = await display.TrackAsync((message, observe) => new IndexBuilder(environment.Gate).BuildAsync(
                FullPath(result.GetValue(_options.Path) ?? "."), result.GetValue(_options.Configuration) ?? "Debug",
                message, token, observe, new IndexRecordingOptions
                {
                    Resume = result.GetValue(_options.Resume), Jobs = result.GetValue(_options.Jobs),
                    Timeout = result.GetValue(_options.Timeout) ?? TimeSpan.FromHours(2),
                })).ConfigureAwait(false);
            environment.Out.WriteLine($"Recorded {recorded.Tests} test methods in {recorded.Recorded}/{recorded.Projects} projects.");
            environment.Out.WriteLine(recorded.Path);
            return recorded.Recorded == recorded.Projects ? 0 : (int)ImpactExitCode.Analysis;
        }
        catch (OperationCanceledException) { return (int)ImpactExitCode.Cancelled; }
        catch (ImpactException ex) { environment.Error.WriteLine(TextCleaner.Clean(ex.Message)); return (int)ex.ExitCode; }
        catch (Exception ex) { environment.Error.WriteLine(TextCleaner.Clean(ex.Message)); return (int)ImpactExitCode.Analysis; }
    }

    private async Task<int> IndexStatusAsync(ParseResult result, CancellationToken token)
    {
        try
        {
            var git = await GitAdapter.OpenAsync(environment.Gate, FullPath(result.GetValue(_options.Path) ?? "."), token).ConfigureAwait(false);
            var config = result.GetValue(_options.Configuration) ?? "Debug";
            var index = IndexStore.Read(git.Root, config, out var reason);
            if (index is null) { environment.Out.WriteLine("No readable index for " + config + ": " + reason + " Run gm-impact index."); return 0; }
            var changes = await git.ReadChangeSetAsync(new ComparisonRequest(), token).ConfigureAwait(false);
            environment.Out.WriteLine($"Baseline: {index.Commit}; configuration: {config}");
            environment.Out.WriteLine($"Projects: {index.Recordings.Length}/{index.Projects.Length}; test methods: {index.Recordings.Sum(p => p.TestCount)}");
            if (index.Generation is { } generation)
            {
                environment.Out.WriteLine($"Generation: {generation.Id}; tested HEAD: {generation.TestedHead}; {generation.Inputs.Length} recorded changed input(s) relative to anchor.");
                environment.Out.WriteLine($"Skipped rows retaining conservative evidence: {index.Recordings.Sum(p => p.SkippedCounts.Sum())}.");
                try
                {
                    var currentEnvironment = await IndexEnvironment.ReadAsync(environment.Gate, git, token).ConfigureAwait(false);
                    if (!currentEnvironment.Matches(generation)) environment.Out.WriteLine("Recording environment differs; rebuild or establish a compatible baseline.");
                    else
                    {
                        var snapshot = await IndexSnapshot.ReadAsync(git, index.Commit, token).ConfigureAwait(false);
                        var delta = snapshot.Delta(generation, explicitBase: false);
                        environment.Out.WriteLine(delta.Files.Count == 0 ? "No tracked/unignored input delta since the recorded generation." : $"Pending input delta: {delta.Files.Count} file(s); use gm-impact run --indexed.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { environment.Out.WriteLine("Cannot compare recorded generation: " + TextCleaner.Clean(ex.Message)); }
            }
            else environment.Out.WriteLine("Index has no differential generation; rebuild it.");
            environment.Out.WriteLine(index.Commit == changes.Comparison.Head ? "Index anchor matches HEAD." : "Index anchor differs from HEAD; indexed run compares against its recorded generation.");
            var path = IndexStore.Location(git.Root, config);
            environment.Out.WriteLine($"Index size: {new FileInfo(path).Length:N0} bytes; posting payload: {index.Recordings.Sum(p => p.PostingBytes):N0} bytes; uncertain methods: {index.Recordings.Sum(p => p.UncertainCount)}");
            foreach (var project in index.Recordings)
                environment.Out.WriteLine($"  {project.Project}: {project.TestCount:N0} methods; {project.DependencyCount:N0} dependencies; {project.UncertainCount:N0} managed uncertain; {project.ResourceUncertainCount:N0} resource uncertain; {project.PostingBytes:N0} posting bytes");
            environment.Out.WriteLine(path);
            return 0;
        }
        catch (OperationCanceledException) { return (int)ImpactExitCode.Cancelled; }
        catch (ImpactException ex) { environment.Error.WriteLine(TextCleaner.Clean(ex.Message)); return (int)ex.ExitCode; }
    }

    private async Task<int> ExamineAsync(ParseResult result, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var report = await new ImpactDoctor(environment.Gate).ExamineAsync(
            new DoctorRequest(FullPath(result.GetValue(_options.Path) ?? "."))
            {
                Solution = result.GetValue(_options.Solution) is { } solution ? FullPath(solution) : null,
                Configuration = result.GetValue(_options.Configuration),
            },
            cancellationToken).ConfigureAwait(false);
        CreateOutput(result).Write(ReportDocumentFactory.Create(report, clock.Elapsed));
        return (int)report.ExitCode;
    }

    private CliOutput CreateOutput(ParseResult result)
    {
        var format = result.GetValue(_options.Format);
        if (format == OutputFormat.Auto)
            format = environment.IsOutputInteractive && !environment.IsCi ? OutputFormat.Rich : OutputFormat.Plain;
        return new CliOutput(
            environment,
            format,
            result.GetValue(_options.Quiet),
            result.GetValue(_options.Verbose),
            result.GetValue(_options.NoColor) || environment.NoColor);
    }

    private string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path, environment.CurrentDirectory);
        }
        catch (ArgumentException ex)
        {
            throw new ImpactException(ImpactExitCode.CommandLine, $"The path '{path}' is not correct: {ex.Message}", ex);
        }
    }

    /// <summary>The action of the library reads the version of the program that started, which is not always this one.</summary>
    private sealed class VersionAction : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            parseResult.InvocationConfiguration.Output.WriteLine(Version);
            return 0;
        }
    }
}
