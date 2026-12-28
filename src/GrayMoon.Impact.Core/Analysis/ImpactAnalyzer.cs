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

    /// <summary>False in "analyze", which starts no restore.</summary>
    public bool AllowRestore { get; init; }
}

/// <param name="Root">The full path of the root of the working tree.</param>
/// <param name="Changes">Null when the person asked for the full suite.</param>
/// <param name="Projects">Null when the change set is empty, because the tool then reads no project.</param>
public sealed record AnalysisResult(
    string Root,
    ChangeSet? Changes,
    ProjectGraph? Projects,
    TestPlan Plan,
    IReadOnlyList<ImpactWarning> Warnings);

/// <summary>The part of the pipeline from the change to the plan. It starts no test.</summary>
public sealed class ImpactAnalyzer(IProcessGate gate)
{
    private const int MaxAnalyses = 2;

    public async Task<AnalysisResult> AnalyzeAsync(AnalysisRequest request, CancellationToken cancellationToken)
    {
        var git = await GitAdapter.OpenAsync(gate, request.Folder, cancellationToken).ConfigureAwait(false);
        if (request.All)
        {
            var graph = await ReadProjectsAsync(git, request, cancellationToken).ConfigureAwait(false);
            return Create(git.Root, null, graph, new ProjectSelector(graph).SelectAll([], []));
        }

        for (var analysis = 1; ; analysis++)
        {
            var before = await ReadStateAsync(git, request.Comparison, cancellationToken).ConfigureAwait(false);
            if (before.Changes.Files.Count == 0)
                return new AnalysisResult(git.Root, before.Changes, null, new TestPlan(false, [], [], []), []);

            var graph = await ReadProjectsAsync(git, request, cancellationToken).ConfigureAwait(false);
            var selector = new ProjectSelector(graph);
            var plan = selector.Select(before.Changes);

            var after = await ReadStateAsync(git, request.Comparison, cancellationToken).ConfigureAwait(false);
            if (before.IsSameAs(after))
                return Create(git.Root, before.Changes, graph, plan);

            if (analysis == MaxAnalyses)
            {
                // The files do not stay the same long enough for a selection that is correct for all of them.
                var latest = selector.Select(after.Changes);
                var all = selector.SelectAll([new SelectionReason(ReasonCodes.FilesChanged, null), .. latest.FullSuiteReasons], latest.Files);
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
                AllowRestore = request.AllowRestore,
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
