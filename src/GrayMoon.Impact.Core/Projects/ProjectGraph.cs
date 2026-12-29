namespace GrayMoon.Impact.Core.Projects;

/// <param name="Path">The project file.</param>
/// <param name="Items">The project items below the root, also linked files.</param>
/// <param name="References">The project files it refers to directly, below the root.</param>
/// <param name="UsesMtp">It runs its tests with Microsoft.Testing.Platform, which the tool does not support.</param>
public sealed record Project(
    string Path,
    IReadOnlySet<string> Items,
    IReadOnlyList<string> References,
    bool IsTestProject,
    bool UsesMtp)
{
    public string Folder => RepoPath.FolderOf(Path);

    /// <summary>The number of target frameworks that VSTest starts tests for. Each one gives a result file.</summary>
    public int TestFrameworkCount { get; init; } = 1;
}

/// <param name="Projects">The projects of the project scope, in ordinal order of their paths.</param>
/// <param name="OtherProjectFiles">Project files on disk that are not in the project scope.</param>
public sealed record ProjectGraph(
    IReadOnlyList<Project> Projects,
    IReadOnlyList<string> OtherProjectFiles,
    IReadOnlyList<ImpactWarning> Warnings);
