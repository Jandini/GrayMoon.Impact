using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Provider;

namespace GrayMoon.Impact.Core.Doctor;

public enum DoctorStatus
{
    Ok,

    /// <summary>Something is missing that the default selection does not need.</summary>
    Note,
    Warning,
    Failed,
}

public sealed record DoctorCheck(string Name, DoctorStatus Status, string Message);

public sealed record DoctorRequest(string Folder)
{
    public string? Solution { get; init; }

    public string? Configuration { get; init; }
}

public sealed record DoctorReport(ImpactOutcome Outcome, ImpactExitCode ExitCode, IReadOnlyList<DoctorCheck> Checks);

/// <summary>Examines what the commands need. It changes nothing and installs nothing.</summary>
public sealed class ImpactDoctor(IProcessGate gate, string? searchPath)
{
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(60);

    private readonly List<DoctorCheck> _checks = [];
    private readonly List<ImpactExitCode> _failures = [];

    public async Task<DoctorReport> ExamineAsync(DoctorRequest request, CancellationToken cancellationToken)
    {
        try
        {
            GitAdapter? git = null;
            await ExamineAsync("git", async () => Ok("git", await ReadVersionAsync(new ProcessRequest("git", ["--version"], ExistingFolder(request.Folder)) { Timeout = CommandLimit }, cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
            await ExamineAsync("repository", async () =>
            {
                git = await GitAdapter.OpenAsync(gate, request.Folder, cancellationToken).ConfigureAwait(false);
                Ok("repository", git.Root);
            }).ConfigureAwait(false);

            var folder = git?.Root ?? ExistingFolder(request.Folder);
            var hasSdk = await ExamineAsync("dotnet", async () => Ok("dotnet", $".NET SDK {await ReadVersionAsync(DotnetCommand.Create(folder, CommandLimit, "--version"), cancellationToken).ConfigureAwait(false)}")).ConfigureAwait(false);
            if (hasSdk)
            {
                await ExamineAsync("runner", async () => Ok("runner", await ReadVersionAsync(DotnetCommand.Create(folder, CommandLimit, "vstest", "--help"), cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
                if (git is not null)
                    await ExamineAsync("projects", () => ExamineProjectsAsync(git, request, cancellationToken)).ConfigureAwait(false);
            }

            await ExamineProviderAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DoctorReport(ImpactOutcome.Cancelled, ImpactExitCode.Cancelled, _checks);
        }

        return _failures.Count == 0 ? new DoctorReport(ImpactOutcome.Ready, ImpactExitCode.Success, _checks)
            : _failures.Contains(ImpactExitCode.Prerequisite) ? new DoctorReport(ImpactOutcome.PrerequisiteMissing, ImpactExitCode.Prerequisite, _checks)
            : new DoctorReport(ImpactOutcome.AnalysisFailed, ImpactExitCode.Analysis, _checks);
    }

    private async Task ExamineProjectsAsync(GitAdapter git, DoctorRequest request, CancellationToken cancellationToken)
    {
        var files = await git.ReadProjectFilesAsync(cancellationToken).ConfigureAwait(false);
        var solution = request.Solution is null ? null : await git.ResolveFileAsync(request.Solution, cancellationToken).ConfigureAwait(false);
        var graph = await new ProjectReader(gate).ReadAsync(
            new ProjectReadRequest(git.Root, files) { Solution = solution, Configuration = request.Configuration },
            cancellationToken).ConfigureAwait(false);

        var tests = graph.Projects.Where(project => project.IsTestProject).ToList();
        _checks.Add(new("projects", tests.Count > 0 ? DoctorStatus.Ok : DoctorStatus.Warning, $"{graph.Projects.Count} projects with {tests.Count} test projects."));
        foreach (var project in tests.Where(project => project.UsesMtp))
            _checks.Add(new("projects", DoctorStatus.Warning, $"{project.Path}: The project uses Microsoft.Testing.Platform. The tool supports only VSTest and cannot start its tests."));
        foreach (var warning in graph.Warnings)
            _checks.Add(new("projects", DoctorStatus.Warning, $"{warning.Path}: {warning.Message}"));
    }

    private async Task ExamineProviderAsync(string folder, CancellationToken cancellationToken)
    {
        const string Unused = "The default selection of whole test projects does not use it.";
        if (ProviderCommand.Find(searchPath) is not { } command)
        {
            _checks.Add(new("provider", DoctorStatus.Note, $"CodeGraph is not installed. {Unused}"));
            return;
        }

        var result = await gate.RunAsync(command.Create(folder, CommandLimit, "--version"), cancellationToken).ConfigureAwait(false);
        var text = result.Output.Trim();
        if (!result.Succeeded || !Version.TryParse(text, out _))
            _checks.Add(new("provider", DoctorStatus.Note, $"CodeGraph does not give its version. {Unused}"));
        else if (text != ProviderCommand.SupportedVersion)
            _checks.Add(new("provider", DoctorStatus.Note, $"CodeGraph {text} is not the version that '--level class' supports, which is {ProviderCommand.SupportedVersion}. {Unused}"));
        else
            Ok("provider", $"CodeGraph {text}");
    }

    private async Task<bool> ExamineAsync(string name, Func<Task> examine)
    {
        try
        {
            await examine().ConfigureAwait(false);
            return true;
        }
        catch (ImpactException ex)
        {
            _checks.Add(new(name, DoctorStatus.Failed, ex.Message));
            _failures.Add(ex.ExitCode);
            return false;
        }
    }

    private async Task<string> ReadVersionAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        var result = await gate.RunAsync(request, cancellationToken).ConfigureAwait(false);
        return result.Succeeded
            ? result.Output.TrimStart().Split('\n', 2)[0].Trim()
            : throw new ImpactException(ImpactExitCode.Prerequisite, $"The command '{request.Program} {string.Join(' ', request.Arguments)}' failed. {DotnetCommand.LastLines(result)}");
    }

    private void Ok(string name, string message) => _checks.Add(new(name, DoctorStatus.Ok, message));

    /// <summary>A program cannot start in a folder that does not exist. The check of the repository reports that folder.</summary>
    private static string ExistingFolder(string folder) => Directory.Exists(folder) ? folder : Path.GetTempPath();
}
