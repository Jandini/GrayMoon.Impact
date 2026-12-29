using System.Collections.Concurrent;
using System.Text.Json;
using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Projects;

/// <param name="Root">The full path of the root of the working tree.</param>
/// <param name="ProjectFiles">All project files on disk.</param>
public sealed record ProjectReadRequest(string Root, IReadOnlyList<string> ProjectFiles)
{
    /// <summary>The full path of a solution file that limits the project scope.</summary>
    public string? Solution { get; init; }

    public string? Configuration { get; init; }

    /// <summary>False in "analyze", which starts no restore.</summary>
    public bool AllowRestore { get; init; }
}

/// <summary>Reads projects with MSBuild. It builds nothing.</summary>
public sealed class ProjectReader(IProcessGate gate)
{
    internal static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(120);
    internal static readonly TimeSpan RestoreLimit = TimeSpan.FromMinutes(10);

    private const int ParallelReads = 4;

    public async Task<ProjectGraph> ReadAsync(ProjectReadRequest request, CancellationToken cancellationToken)
    {
        var warnings = new ConcurrentBag<ImpactWarning>();
        var read = new Dictionary<string, ReadProject>(RepoPath.Comparer);

        var next = request.Solution is null
            ? request.ProjectFiles
            : await ReadSolutionAsync(request, warnings, cancellationToken).ConfigureAwait(false);
        while (next.Count > 0)
        {
            foreach (var project in await ReadProjectsAsync(request, next, warnings, cancellationToken).ConfigureAwait(false))
                read.Add(project.Path, project);

            // A referenced project is in the scope also when the solution does not list it or when Git ignores it.
            next = read.Values.SelectMany(project => project.References).Where(path => !read.ContainsKey(path)).Distinct(RepoPath.Comparer).ToList();
        }

        var selectsMtp = GlobalJson.SelectsMtp(request.Root);
        var projects = read.Values
            .OrderBy(project => project.Path, StringComparer.Ordinal)
            .Select(project => Classify(project, selectsMtp, warnings))
            .ToList();

        return new ProjectGraph(
            projects,
            [.. request.ProjectFiles.Where(path => !read.ContainsKey(path))],
            [.. warnings.Distinct().OrderBy(warning => warning.Path, StringComparer.Ordinal).ThenBy(warning => warning.Code, StringComparer.Ordinal).ThenBy(warning => warning.Message, StringComparer.Ordinal)]);
    }

    private static Project Classify(ReadProject project, bool globalJsonSelectsMtp, ConcurrentBag<ImpactWarning> warnings)
    {
        var evaluations = project.Evaluations;
        var usesMtp = evaluations.Any(evaluation => evaluation.SelectsMtp);

        if (!usesMtp && evaluations.Any(evaluation => evaluation is { IsMtpApplication: true, IsTestProject: false }))
        {
            usesMtp = project.HasTestAttribute;
            if (!usesMtp)
                warnings.Add(new(WarningCodes.MtpWithoutTests, project.Path, "The project has the settings of Microsoft.Testing.Platform, but the tool found no test in it. It is not a test project."));
        }

        var isTest = usesMtp
            || evaluations.Any(evaluation => evaluation.IsTestProject)
            || (!project.IsRestored && evaluations.Any(evaluation => evaluation.HasTestPackage));
        usesMtp |= isTest && globalJsonSelectsMtp;

        if (!isTest && project.References.Count > 0 && project.HasTestAttribute)
            warnings.Add(new(WarningCodes.TestPackagesIndirect, project.Path, "The project contains tests, but 'dotnet test' starts none of them. A test project needs its own reference to the test packages."));
        if (!project.IsRestored)
            warnings.Add(new(WarningCodes.ProjectNotRestored, project.Path, "The project has no current restore, so the plan can be incomplete."));

        return new Project(project.Path, project.Items, project.References, isTest, usesMtp)
        {
            TestFrameworkCount = Math.Max(1, evaluations.Count(evaluation => evaluation.IsTestProject)),
        };
    }

    private async Task<IReadOnlyList<string>> ReadSolutionAsync(ProjectReadRequest request, ConcurrentBag<ImpactWarning> warnings, CancellationToken cancellationToken)
    {
        var solution = request.Solution!;
        if (!File.Exists(solution))
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The solution file '{solution}' does not exist.");

        var result = await gate.RunAsync(DotnetCommand.Create(request.Root, ReadLimit, "sln", solution, "list"), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
            throw await FailAsync(request, ImpactExitCode.Analysis, $"The solution file '{solution}' cannot be read. {DotnetCommand.LastLines(result)}", cancellationToken).ConfigureAwait(false);

        // The command translates its title lines. Only a project file has one of the extensions.
        var folder = Path.GetDirectoryName(solution)!;
        var projects = result.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(ProjectFile.IsProjectFile)
            .Select(line => Path.GetFullPath(Path.Combine(folder, line.Replace('\\', Path.DirectorySeparatorChar))));
        return ToRepository(request.Root, projects, RepoPath.FromFull(request.Root, solution) ?? solution, warnings);
    }

    private async Task<IReadOnlyList<ReadProject>> ReadProjectsAsync(ProjectReadRequest request, IReadOnlyList<string> paths, ConcurrentBag<ImpactWarning> warnings, CancellationToken cancellationToken)
    {
        var projects = await ReadManyAsync(request, paths, warnings, cancellationToken).ConfigureAwait(false);
        if (!request.AllowRestore || projects.All(project => project.IsRestored))
            return projects;

        var ready = projects.Where(project => project.IsRestored).ToList();
        var missing = projects.Where(project => !project.IsRestored).ToList();
        var next = WithoutReferences(missing);
        while (missing.Count > 0)
        {
            foreach (var project in next)
                await RestoreAsync(request, project, cancellationToken).ConfigureAwait(false);

            var again = await ReadManyAsync(request, [.. missing.Select(project => project.Path)], warnings, cancellationToken).ConfigureAwait(false);

            // After its own restore the tool asks no more: what a package does not activate then is the choice of the project.
            var ended = again.Where(project => project.IsRestored || next.Any(own => RepoPath.Comparer.Equals(own.Path, project.Path))).ToList();
            ready.AddRange(ended.Select(project => project with { IsRestored = true }));
            missing = [.. again.Except(ended)];
            next = missing;
        }

        return ready;
    }

    /// <summary>The restore of a project also restores the projects it refers to, so these need no restore of their own.</summary>
    private static List<ReadProject> WithoutReferences(List<ReadProject> projects)
    {
        var references = projects.SelectMany(project => project.References).ToHashSet(RepoPath.Comparer);
        return [.. projects.Where(project => !references.Contains(project.Path))];
    }

    private async Task RestoreAsync(ProjectReadRequest request, ReadProject project, CancellationToken cancellationToken)
    {
        var result = await gate.RunAsync(
            DotnetCommand.Create(request.Root, RestoreLimit, "restore", RepoPath.ToFull(request.Root, project.Path)),
            cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
            throw new ImpactException(ImpactExitCode.BuildOrRunner, $"The restore of '{project.Path}' reached the time limit of {RestoreLimit.TotalMinutes:0} min.");
        if (result.ExitCode != 0)
            throw new ImpactException(ImpactExitCode.BuildOrRunner, $"The restore of '{project.Path}' failed. {DotnetCommand.LastLines(result)}");
    }

    private async Task<IReadOnlyList<ReadProject>> ReadManyAsync(ProjectReadRequest request, IReadOnlyList<string> paths, ConcurrentBag<ImpactWarning> warnings, CancellationToken cancellationToken)
    {
        var projects = new ReadProject[paths.Count];
        await Parallel.ForAsync(
            0,
            paths.Count,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelReads, CancellationToken = cancellationToken },
            async (index, token) => projects[index] = await ReadOneAsync(request, paths[index], warnings, token).ConfigureAwait(false)).ConfigureAwait(false);
        return projects;
    }

    private async Task<ReadProject> ReadOneAsync(ProjectReadRequest request, string path, ConcurrentBag<ImpactWarning> warnings, CancellationToken cancellationToken)
    {
        var first = await EvaluateAsync(request, path, targetFramework: null, cancellationToken).ConfigureAwait(false);
        var evaluations = new List<ProjectEvaluation>();
        foreach (var framework in first.TargetFrameworks)
            evaluations.Add(await EvaluateAsync(request, path, framework, cancellationToken).ConfigureAwait(false));
        if (evaluations.Count == 0)
            evaluations.Add(first);

        var all = evaluations.Append(first).ToList();
        return new ReadProject(
            path,
            all.SelectMany(evaluation => evaluation.Files)
                .Select(file => RepoPath.FromFull(request.Root, file))
                .OfType<string>()
                .ToHashSet(RepoPath.Comparer),
            ToRepository(request.Root, all.SelectMany(evaluation => evaluation.References), path, warnings),
            evaluations,
            // Read once: a later restore changes the files, and then one run would have two answers.
            evaluations.All(evaluation => evaluation.IsRestored),
            new Lazy<bool>(() => TestAttributes.ExistIn(all.SelectMany(evaluation => evaluation.SourceFiles).Distinct(RepoPath.Comparer))));
    }

    private async Task<ProjectEvaluation> EvaluateAsync(ProjectReadRequest request, string path, string? targetFramework, CancellationToken cancellationToken)
    {
        List<string> arguments = ["msbuild", RepoPath.ToFull(request.Root, path), .. ProjectEvaluation.Arguments];
        if (request.Configuration is not null)
            arguments.Add("-property:Configuration=" + Escape(request.Configuration));
        if (targetFramework is not null)
            arguments.Add("-property:TargetFramework=" + Escape(targetFramework));

        var result = await gate.RunAsync(DotnetCommand.Create(request.Root, ReadLimit, arguments), cancellationToken).ConfigureAwait(false);
        if (result.TimedOut)
            throw new ImpactException(ImpactExitCode.Analysis, $"The read of the project '{path}' reached the time limit of {ReadLimit.TotalSeconds:0} s.");
        if (!result.Succeeded)
            throw await FailAsync(request, ImpactExitCode.Analysis, $"The project '{path}' cannot be read. {DotnetCommand.LastLines(result)}", cancellationToken).ConfigureAwait(false);

        try
        {
            return ProjectEvaluation.Parse(result.Output);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ImpactException(ImpactExitCode.Analysis, $"MSBuild gave no usable answer for the project '{path}'. {DotnetCommand.LastLines(result)}", ex);
        }
    }

    /// <summary>Without a usable SDK each command fails. The missing SDK is then the message, not the project.</summary>
    private async Task<ImpactException> FailAsync(ProjectReadRequest request, ImpactExitCode exitCode, string message, CancellationToken cancellationToken)
    {
        var sdk = await gate.RunAsync(DotnetCommand.Create(request.Root, ReadLimit, "--version"), cancellationToken).ConfigureAwait(false);
        return sdk.Succeeded
            ? new ImpactException(exitCode, message)
            : new ImpactException(ImpactExitCode.Prerequisite, $"The repository has no usable .NET SDK. {DotnetCommand.LastLines(sdk)}");
    }

    private static List<string> ToRepository(string root, IEnumerable<string> projects, string owner, ConcurrentBag<ImpactWarning> warnings)
    {
        var paths = new List<string>();
        foreach (var project in projects.Distinct(RepoPath.Comparer))
        {
            if (RepoPath.FromFull(root, project) is not { } path)
                warnings.Add(new(WarningCodes.ReferenceOutsideRepository, owner, $"The project '{project}' is outside the repository. The tool does not examine it."));
            else if (!File.Exists(project))
                warnings.Add(new(WarningCodes.ReferenceNotFound, owner, $"The project '{path}' does not exist."));
            else if (ProjectFile.IsProjectFile(path))
                paths.Add(path);
        }

        return paths;
    }

    /// <summary>MSBuild reads these characters in a property as separators or as escapes.</summary>
    private static string Escape(string value) =>
        value.Replace("%", "%25").Replace(";", "%3B").Replace(",", "%2C").Replace("\"", "%22").Replace("$", "%24").Replace("@", "%40");

    private sealed record ReadProject(
        string Path,
        IReadOnlySet<string> Items,
        IReadOnlyList<string> References,
        IReadOnlyList<ProjectEvaluation> Evaluations,
        bool IsRestored,
        Lazy<bool> TestAttribute)
    {
        public bool HasTestAttribute => TestAttribute.Value;
    }
}
