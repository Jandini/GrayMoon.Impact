using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Git;

/// <summary>The comparisons of GI-01 to GI-05 and the fingerprint of GI-06, with real repositories.</summary>
public sealed class GitAdapterTests : IDisposable
{
    private readonly GitFixture _git = new();

    public void Dispose() => _git.Dispose();

    private static string[] Show(ChangeSet changes) =>
        [.. changes.Files.Select(file => $"{file.Kind.ToString()[0]} {file.Path}{(file.IsSubmodule ? " submodule" : "")}")];

    [Fact]
    public async Task Without_a_base_it_compares_head_with_staged_unstaged_and_untracked_files()
    {
        _git.Write("staged.txt", "1");
        _git.Write("unstaged.txt", "1");
        _git.Write("same.txt", "1");
        _git.Write(".gitignore", "ignored.txt\n");
        var head = _git.Commit();
        _git.Write("staged.txt", "2");
        _git.Git("add", "staged.txt");
        _git.Write("unstaged.txt", "2");
        _git.Write("new folder/untracked.txt", "1");
        _git.Write("ignored.txt", "1");

        var changes = await _git.ChangesAsync();

        Assert.Equal(["A new folder/untracked.txt", "M staged.txt", "M unstaged.txt"], Show(changes));
        Assert.Equal(new Comparison(head, head, TargetIsWorkingTree: true, UsesMergeBase: false), changes.Comparison);
    }

    [Fact]
    public async Task Each_form_of_the_comparison_has_its_own_base_and_target()
    {
        _git.Write("a.txt", "1");
        var fork = _git.Commit();
        _git.Git("checkout", "-q", "-b", "work");
        _git.Write("work.txt", "1");
        var work = _git.Commit();
        _git.Git("checkout", "-q", "main");
        _git.Write("main.txt", "1");
        var main = _git.Commit();
        _git.Git("checkout", "-q", "work");

        Assert.Equal(["D main.txt", "A work.txt"], Show(await _git.ChangesAsync("main", "work")));
        var merged = await _git.ChangesAsync("main", "work", mergeBase: true);
        Assert.Equal(["A work.txt"], Show(merged));
        Assert.Equal(new Comparison(fork, work, TargetIsWorkingTree: false, UsesMergeBase: true), merged.Comparison);

        _git.Write("untracked.txt", "1");
        Assert.Equal(["D main.txt", "A untracked.txt", "A work.txt"], Show(await _git.ChangesAsync(main)));
        Assert.Equal(["A untracked.txt", "A work.txt"], Show(await _git.ChangesAsync("main", mergeBase: true)));
    }

    [Theory]
    [InlineData("staged")]
    [InlineData("unstaged")]
    [InlineData("untracked")]
    public async Task A_head_needs_a_working_tree_without_changes(string change)
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        _git.Write(change == "untracked" ? "b.txt" : "a.txt", "2");
        if (change == "staged")
            _git.Git("add", "-A");

        await AssertPrerequisiteAsync("HEAD", "HEAD");
    }

    [Fact]
    public async Task A_head_must_be_the_commit_of_the_working_tree()
    {
        var first = _git.Commit();
        _git.Commit();

        await AssertPrerequisiteAsync(first, first);
    }

    [Fact]
    public async Task A_missing_commit_or_merge_base_is_never_an_empty_change_set()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        _git.Git("checkout", "-q", "--orphan", "other");
        _git.Commit("a different root");

        await AssertPrerequisiteAsync("no-such-branch");
        await AssertPrerequisiteAsync("--output=owned.txt");
        await AssertPrerequisiteAsync("main", mergeBase: true);
        Assert.False(File.Exists(Path.Combine(_git.Root, "owned.txt")));
    }

    [Fact]
    public async Task A_repository_without_a_commit_is_a_missing_prerequisite() => await AssertPrerequisiteAsync(null);

    [Fact]
    public async Task A_folder_outside_a_repository_is_a_missing_prerequisite()
    {
        var error = await Assert.ThrowsAsync<ImpactException>(() => _git.OpenAsync(_git.Outside));

        Assert.Equal(ImpactExitCode.Prerequisite, error.ExitCode);
    }

    [Fact]
    public async Task A_renamed_file_is_one_deleted_and_one_new_file()
    {
        _git.Write("old.txt", "a long line that Git finds again\n");
        _git.Commit();
        _git.Git("config", "diff.renames", "copies");
        _git.Git("mv", "old.txt", "new.txt");

        Assert.Equal(["A new.txt", "D old.txt"], Show(await _git.ChangesAsync()));
    }

    [Fact]
    public async Task A_file_that_only_left_the_git_index_is_one_changed_file()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        _git.Git("rm", "-q", "--cached", "a.txt");

        Assert.Equal(["M a.txt"], Show(await _git.ChangesAsync()));
    }

    [Fact]
    public async Task A_changed_file_mode_is_a_change()
    {
        _git.Write("tool.sh", "true\n");
        var from = _git.Commit();
        _git.Git("update-index", "--chmod=+x", "tool.sh");
        // Windows has no file mode on disk. On Linux and macOS the working tree must have the new mode too.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(_git.Root, "tool.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _git.Git("commit", "-q", "-m", "mode");

        Assert.Equal(["M tool.sh"], Show(await _git.ChangesAsync(from, null)));
    }

    private async Task AssertPrerequisiteAsync(string? from, string? head = null, bool mergeBase = false)
    {
        var error = await Assert.ThrowsAsync<ImpactException>(() => _git.ChangesAsync(from, head, mergeBase));
        Assert.Equal(ImpactExitCode.Prerequisite, error.ExitCode);
    }
}
