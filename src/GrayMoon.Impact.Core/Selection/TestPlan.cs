using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Selection;

/// <summary>Why a plan contains the full suite or a whole project. The codes are stable.</summary>
public static class ReasonCodes
{
    public const string FilesChanged = "files-changed";
    public const string CentralFile = "central-file";
    public const string NoOwner = "no-owner";
    public const string SubmoduleChanged = "submodule-changed";
    public const string ProjectDeleted = "project-deleted";
    public const string HistoricalOwnershipUnknown = "historical-ownership-unknown";
    public const string OwnerOutsideScope = "owner-outside-scope";


}

/// <summary>What the rules say about one changed file.</summary>
public enum FileEffect
{
    /// <summary>The file has owners, and test projects are in their closure.</summary>
    Tests,

    /// <summary>The file has owners, but no test project is in their closure.</summary>
    NoTests,

    /// <summary>The file cannot change a test.</summary>
    Inert,

    /// <summary>The file selects the full suite.</summary>
    FullSuite,
}

/// <param name="Owners">The paths of the owner projects.</param>
/// <param name="TestProjects">The paths of the test projects in the closure of the owners.</param>
/// <param name="ReasonCode">One of <see cref="ReasonCodes"/> for the full suite, or else null.</param>
public sealed record FileDecision(
    ChangedFile File,
    FileEffect Effect,
    IReadOnlyList<string> Owners,
    IReadOnlyList<string> TestProjects,
    string? ReasonCode = null);

/// <param name="Path">The changed file that is the reason, or null when no single file is.</param>
public sealed record SelectionReason(string Code, string? Path);

/// <param name="IsFullSuite">The plan contains all test projects of the project scope.</param>
/// <param name="FullSuiteReasons">Empty when the person asked for the full suite.</param>
/// <param name="Projects">The test projects to start, in ordinal order of their paths.</param>
/// <param name="Files">One decision for each changed file.</param>
public sealed record TestPlan(
    bool IsFullSuite,
    IReadOnlyList<SelectionReason> FullSuiteReasons,
    IReadOnlyList<Project> Projects,
    IReadOnlyList<FileDecision> Files)
{
    public IReadOnlyDictionary<string, MethodSelection> MethodSelections { get; init; } = new Dictionary<string, MethodSelection>(RepoPath.Comparer);
}
