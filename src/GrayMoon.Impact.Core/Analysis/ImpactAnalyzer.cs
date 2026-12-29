using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Analysis;

/// <param name="Folder">A folder in the working tree.</param>
public sealed record AnalysisRequest(string Folder)
{
    public ComparisonRequest Comparison { get; init; } = new();

    /// <summary>Selects the full suite without a comparison.</summary>
    public bool All { get; init; }

    /// <summary>The full path of a solution file that limits the project scope.</summary>
    public string? Solution { get; init; }

    public string? Configuration { get; init; }

    /// <summary>False in "analyze", which starts no restore and does not update the provider index.</summary>
    public bool AllowChanges { get; init; }

    /// <summary>Removes test classes from the selected projects. This is experimental and needs CodeGraph.</summary>
    public bool ClassLevel { get; init; }

    /// <summary>The value of PATH, where the class level finds CodeGraph.</summary>
    public string? SearchPath { get; init; }
}

/// <param name="Root">The full path of the root of the working tree.</param>
/// <param name="Changes">Null when the person asked for the full suite.</param>
/// <param name="Projects">Null when the change set is empty, because the tool then reads no project.</param>
public sealed record AnalysisResult(
    string Root,
    ChangeSet? Changes,
    ProjectGraph? Projects,
    TestPlan Plan,
    IReadOnlyList<ImpactWarning> Warnings)
{
    /// <summary>The solution file that limits the project scope: relative to the root, or its full path when it is outside.</summary>
    public string? Solution { get; init; }
}

/// <summary>The part of the pipeline from the change to the plan. It starts no test.</summary>
public sealed class ImpactAnalyzer(IProcessGate gate)
{
    private const int MaxAnalyses = 2;

    public async Task<AnalysisResult> AnalyzeAsync(AnalysisRequest request, CancellationToken cancellationToken)
    {
        var git = await GitAdapter.OpenAsync(gate, request.Folder, cancellationToken).ConfigureAwait(false);
        if (request.Solution is not null)
            request = request with { Solution = await git.ResolveFileAsync(request.Solution, cancellationToken).ConfigureAwait(false) };

        var result = await AnalyzeAsync(git, request, cancellationToken).ConfigureAwait(false);
        return result with { Solution = request.Solution is null ? null : RepoPath.FromFull(git.Root, request.Solution) ?? request.Solution };
    }

    private async Task<AnalysisResult> AnalyzeAsync(GitAdapter git, AnalysisRequest request, CancellationToken cancellationToken)
    {
        if (request.All)
        {
            var graph = await ReadProjectsAsync(git, request, cancellationToken).ConfigureAwait(false);
            return Create(git.Root, null, graph, new ProjectSelector(graph).SelectAll([], []));
        }

        var indexUpdated = false;
        for (var analysis = 1; ; analysis++)
        {
            var before = await ReadStateAsync(git, request.Comparison, cancellationToken).ConfigureAwait(false);
            if (before.Changes.Files.Count == 0)
                return new AnalysisResult(git.Root, before.Changes, null, new TestPlan(false, [], [], []), []);

            var graph = await ReadProjectsAsync(git, request, cancellationToken).ConfigureAwait(false);
            var selector = new ProjectSelector(graph);
            var classes = new ClassAnalyzer(gate, request.SearchPath, git.Root, graph);
            var plan = selector.Select(before.Changes);
            if (request.ClassLevel)
            {
                plan = plan with { Classes = await classes.SelectAsync(plan, request.AllowChanges, cancellationToken).ConfigureAwait(false) };
                plan = plan with { Classes = plan.Classes with { IndexUpdated = indexUpdated |= plan.Classes.IndexUpdated } };
            }

            var after = await ReadStateAsync(git, request.Comparison, cancellationToken).ConfigureAwait(false);
            if (before.IsSameAs(after))
                return Create(git.Root, before.Changes, graph, plan);

            if (analysis == MaxAnalyses)
            {
                // The files do not stay the same long enough for a selection that is correct for all of them.
                var latest = selector.Select(after.Changes);
                var all = selector.SelectAll([new SelectionReason(ReasonCodes.FilesChanged, null), .. latest.FullSuiteReasons], latest.Files);
                if (request.ClassLevel)
                    all = all with { Classes = await classes.SelectAsync(all, false, cancellationToken).ConfigureAwait(false) with { IndexUpdated = indexUpdated } };
                return Create(git.Root, after.Changes, graph, all);
            }
        }
    }

    private async Task<ProjectGraph> ReadProjectsAsync(GitAdapter git, AnalysisRequest request, CancellationToken cancellationToken)
    {
        var files = await git.ReadProjectFilesAsync(cancellationToken).ConfigureAwait(false);
        return await new ProjectReader(gate).ReadAsync(
            new ProjectReadRequest(git.Root, files)
            {
                Solution = request.Solution,
                Configuration = request.Configuration,
                AllowRestore = request.AllowChanges,
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<TargetState> ReadStateAsync(GitAdapter git, ComparisonRequest comparison, CancellationToken cancellationToken)
    {
        var changes = await git.ReadChangeSetAsync(comparison, cancellationToken).ConfigureAwait(false);
        return new TargetState(changes, await git.ReadFingerprintAsync(changes, cancellationToken).ConfigureAwait(false));
    }

    private static AnalysisResult Create(string root, ChangeSet? changes, ProjectGraph graph, TestPlan plan)
    {
        var notSupported = plan.Projects
            .Where(project => project.UsesMtp)
            .Select(project => new ImpactWarning(WarningCodes.MtpNotSupported, project.Path, "The project runs its tests with Microsoft.Testing.Platform. The tool supports only VSTest and cannot start them."));
        return new AnalysisResult(root, changes, graph, plan, [.. graph.Warnings, .. notSupported]);
    }

    private sealed record TargetState(ChangeSet Changes, string Fingerprint)
    {
        /// <summary>The list also shows a file that changed after the read of the list and before its fingerprint.</summary>
        public bool IsSameAs(TargetState other) =>
            Fingerprint == other.Fingerprint
            && Changes.Comparison == other.Changes.Comparison
            && Changes.Files.SequenceEqual(other.Changes.Files);
    }
}
