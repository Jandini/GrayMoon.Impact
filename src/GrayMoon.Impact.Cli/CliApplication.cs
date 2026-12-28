using System.CommandLine;
using System.CommandLine.Invocation;
using System.Diagnostics;
using System.Reflection;
using GrayMoon.Impact.Cli.Output;
using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Doctor;
using GrayMoon.Impact.Core.Git;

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
            analyze, _options.Path, _options.Solution, _options.Base, _options.Head, _options.MergeBase, _options.Level,
            _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        analyze.SetAction((result, token) => ExecuteAsync(result, "analyze", ImpactMode.Analyze, token));

        var run = new Command("run", "Runs the affected test projects with 'dotnet test' and VSTest. This executes code of the repository.");
        _options.AddTo(
            run, _options.Path, _options.Solution, _options.Base, _options.Head, _options.MergeBase, _options.All, _options.Level,
            _options.Shadow, _options.DryRun, _options.Timeout, _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        run.SetAction((result, token) => ExecuteAsync(result, "run", result.GetValue(_options.Shadow) ? ImpactMode.Shadow : result.GetValue(_options.DryRun) ? ImpactMode.DryRun : ImpactMode.Run, token));

        root.Subcommands.Add(analyze);
        root.Subcommands.Add(run);

        var doctor = new Command("doctor", "Examines Git, the .NET SDK, the projects, the runner and CodeGraph. It changes nothing and installs nothing.");
        _options.AddTo(
            doctor, _options.Path, _options.Solution, _options.Configuration, _options.Format, _options.Quiet, _options.Verbose, _options.NoColor);
        doctor.SetAction(ExamineAsync);
        root.Subcommands.Add(doctor);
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
                ClassLevel = result.GetValue(_options.Level) == CliOptions.ClassLevel,
                SearchPath = environment.GetVariable("PATH"),
            })
        {
            Timeout = result.GetValue(_options.Timeout),
            IsCi = environment.IsCi,
        };

        var output = CreateOutput(result);
        var report = await output.TrackAsync(
            observer => new ImpactPipeline(environment.Gate, observer).ExecuteAsync(request, cancellationToken)).ConfigureAwait(false);
        output.Write(ReportDocumentFactory.Create(command, report));
        return (int)report.ExitCode;
    }

    private async Task<int> ExamineAsync(ParseResult result, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var report = await new ImpactDoctor(environment.Gate, environment.GetVariable("PATH")).ExamineAsync(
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
