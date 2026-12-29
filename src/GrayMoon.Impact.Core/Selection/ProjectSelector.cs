using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Selection;

/// <summary>Selects whole test projects. It starts no program and reads no file.</summary>
public sealed class ProjectSelector
{
    private static readonly string[] CentralNames = ["global.json", "nuget.config", ".editorconfig", ".globalconfig"];
    private static readonly string[] CentralExtensions = [".props", ".targets", ".sln", ".slnx", ".slnf"];

    private readonly ProjectGraph _graph;
    private readonly ILookup<string, Project> _projectsByFolder;
    private readonly ILookup<string, Project> _projectsByReference;
    private readonly HashSet<string> _otherFolders;

    public ProjectSelector(ProjectGraph graph)
    {
        _graph = graph;
        _projectsByFolder = graph.Projects.ToLookup(project => project.Folder, RepoPath.Comparer);
        _projectsByReference = graph.Projects
            .SelectMany(project => project.References, (project, reference) => (project, reference))
            .ToLookup(pair => pair.reference, pair => pair.project, RepoPath.Comparer);
        _otherFolders = graph.OtherProjectFiles.Select(RepoPath.FolderOf).ToHashSet(RepoPath.Comparer);
    }

    public TestPlan Select(ChangeSet changes)
    {
        var baseFolders = changes.BaseProjectFiles.Select(RepoPath.FolderOf).ToHashSet(RepoPath.Comparer);
        var files = changes.Files.Select(file => Decide(file, baseFolders)).ToList();
        var reasons = files
            .Where(file => file.ReasonCode is not null)
            .Select(file => new SelectionReason(file.ReasonCode!, file.File.Path))
            .ToList();
        if (reasons.Count > 0)
            return SelectAll(reasons, files);

        var selected = files.SelectMany(file => file.TestProjects).ToHashSet(RepoPath.Comparer);
        return new TestPlan(false, [], [.. _graph.Projects.Where(project => selected.Contains(project.Path))], files);
    }

    public TestPlan SelectAll(IReadOnlyList<SelectionReason> reasons, IReadOnlyList<FileDecision> files) =>
        new(true, reasons, [.. _graph.Projects.Where(project => project.IsTestProject)], files);

    private FileDecision Decide(ChangedFile file, HashSet<string> baseFolders)
    {
        if (file.IsSubmodule)
            return FullSuite(file, ReasonCodes.SubmoduleChanged);
        if (file.Kind == ChangeKind.Deleted && ProjectFile.IsProjectFile(file.Path))
            return FullSuite(file, ReasonCodes.ProjectDeleted);
        if (IsCentral(file.Path))
            return FullSuite(file, ReasonCodes.CentralFile);
        // A deleted file may have been the sole linked item in another project. Current
        // evaluated items cannot prove historical ownership, even for Markdown resources.
        if (file.Kind == ChangeKind.Deleted)
            return FullSuite(file, ReasonCodes.HistoricalOwnershipUnknown);

        var folder = NearestFolder(file.Path, IsTargetFolder);
        var owners = FindOwners(file, folder, baseFolders);
        if (owners.Count > 0)
        {
            var tests = FindTestProjects(owners);
            return new FileDecision(file, tests.Count > 0 ? FileEffect.Tests : FileEffect.NoTests, Paths(owners), Paths(tests));
        }

        if (folder is not null)
            return FullSuite(file, ReasonCodes.OwnerOutsideScope);

        // A folder that had a project in the base is a project folder too, although that project is not there now.
        return IsInert(file.Path) && NearestFolder(file.Path, baseFolders.Contains) is null
            ? new FileDecision(file, FileEffect.Inert, [], [])
            : FullSuite(file, ReasonCodes.NoOwner);
    }

    private HashSet<Project> FindOwners(ChangedFile file, string? folder, HashSet<string> baseFolders)
    {
        var owners = new HashSet<Project>(ReferenceEqualityComparer.Instance);
        owners.UnionWith(_graph.Projects.Where(project => project.Items.Contains(file.Path)));
        if (folder is not null)
            owners.UnionWith(_projectsByFolder[folder]);
        if (file.Kind != ChangeKind.Deleted)
            return owners;

        // MSBuild does not list a file that is gone, so its folder must say which projects used it.
        var baseFolder = NearestFolder(file.Path, baseFolders.Contains);
        if (baseFolder is not null)
            owners.UnionWith(_projectsByFolder[baseFolder]);
        foreach (var source in new[] { folder, baseFolder }.OfType<string>().Distinct(RepoPath.Comparer))
            owners.UnionWith(_graph.Projects.Where(project => HasLinkedFileFrom(project, source)));
        return owners;
    }

    private bool HasLinkedFileFrom(Project project, string folder) =>
        !RepoPath.Comparer.Equals(project.Folder, folder)
        && project.Items.Any(item => NearestFolder(item, IsTargetFolder) is { } owner
            && !RepoPath.Comparer.Equals(owner, project.Folder)
            && RepoPath.FoldersAbove(item).Contains(folder, RepoPath.Comparer));

    private List<Project> FindTestProjects(IEnumerable<Project> owners)
    {
        var closure = new HashSet<Project>(owners, ReferenceEqualityComparer.Instance);
        var next = new Queue<Project>(closure);
        while (next.TryDequeue(out var project))
        {
            foreach (var dependent in _projectsByReference[project.Path])
            {
                if (closure.Add(dependent))
                    next.Enqueue(dependent);
            }
        }

        return [.. closure.Where(project => project.IsTestProject)];
    }

    private bool IsTargetFolder(string folder) => _projectsByFolder.Contains(folder) || _otherFolders.Contains(folder);

    private static string? NearestFolder(string path, Func<string, bool> isProjectFolder) =>
        RepoPath.FoldersAbove(path).FirstOrDefault(isProjectFolder);

    private static bool IsCentral(string path) =>
        CentralNames.Contains(RepoPath.NameOf(path), StringComparer.OrdinalIgnoreCase)
        || CentralExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static bool IsInert(string path) =>
        path.EndsWith(".md", StringComparison.Ordinal) || RepoPath.NameOf(path).StartsWith("LICENSE", StringComparison.Ordinal);

    private static FileDecision FullSuite(ChangedFile file, string code) => new(file, FileEffect.FullSuite, [], [], code);

    private static List<string> Paths(IEnumerable<Project> projects) =>
        [.. projects.Select(project => project.Path).Order(StringComparer.Ordinal)];
}
