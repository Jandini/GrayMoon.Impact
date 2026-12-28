namespace GrayMoon.Impact.Core.Git;

public enum ChangeKind
{
    Added,
    Modified,
    Deleted,
}

/// <param name="IsSubmodule">The path is a submodule in the base or in the target.</param>
public sealed record ChangedFile(string Path, ChangeKind Kind, bool IsSubmodule = false);

/// <summary>What the person asked to compare.</summary>
public sealed record ComparisonRequest(string? Base = null, string? Head = null, bool MergeBase = false);

/// <param name="Base">The commit id of the base.</param>
/// <param name="Head">The commit id of HEAD.</param>
/// <param name="TargetIsWorkingTree">False when the target is the commit <paramref name="Head"/>.</param>
public sealed record Comparison(string Base, string Head, bool TargetIsWorkingTree, bool UsesMergeBase);

/// <param name="Files">All changed files, in ordinal order of their paths.</param>
/// <param name="BaseProjectFiles">The project files that exist in the base.</param>
public sealed record ChangeSet(Comparison Comparison, IReadOnlyList<ChangedFile> Files, IReadOnlyList<string> BaseProjectFiles);
