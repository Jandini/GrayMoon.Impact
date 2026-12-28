using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Git;

/// <summary>Submodules, settings, odd paths, a second working tree and the fingerprint, with real repositories.</summary>
public sealed class GitAdapterStateTests : IDisposable
{
    private readonly GitFixture _git = new();

    public void Dispose() => _git.Dispose();

    private static string[] Show(ChangeSet changes) =>
        [.. changes.Files.Select(file => $"{file.Kind.ToString()[0]} {file.Path}{(file.IsSubmodule ? " submodule" : "")}")];

    [Fact]
    public async Task Marks_new_changed_and_deleted_submodules()
    {
        var other = Path.Combine(_git.Outside, "other");
        GitFixture.GitIn(_git.Outside, "init", "-q", "-b", "main", other);
        GitFixture.GitIn(other, "commit", "-q", "--allow-empty", "-m", "one");
        var empty = _git.Commit();
        _git.Git("submodule", "--quiet", "add", "../other", "libs/other");
        var added = _git.Commit();

        Assert.Contains("A libs/other submodule", Show(await _git.ChangesAsync(empty)));

        GitFixture.GitIn(Path.Combine(_git.Root, "libs/other"), "commit", "-q", "--allow-empty", "-m", "two");
        _git.Git("config", "diff.ignoreSubmodules", "all");
        Assert.Equal(["M libs/other submodule"], Show(await _git.ChangesAsync()));

        _git.Git("rm", "-q", "-f", "libs/other");
        Assert.Contains("D libs/other submodule", Show(await _git.ChangesAsync(added)));
    }

    [Fact]
    public async Task Settings_of_the_person_do_not_change_the_result()
    {
        _git.Write("sub/a.txt", "1");
        _git.Write("b.txt", "1");
        _git.Commit();
        foreach (var (name, value) in new[]
                 {
                     ("diff.relative", "true"), ("diff.external", "false"), ("status.showUntrackedFiles", "no"),
                     ("core.quotePath", "true"), ("color.ui", "always"), ("diff.noprefix", "true"),
                 })
        {
            _git.Git("config", name, value);
        }

        _git.Write("sub/a.txt", "2");
        _git.Write("b.txt", "2");
        _git.Write("ż.txt", "1");

        var git = await _git.OpenAsync(Path.Combine(_git.Root, "sub"));
        var changes = await git.ReadChangeSetAsync(new ComparisonRequest(), default);

        Assert.Equal(["M b.txt", "M sub/a.txt", "A ż.txt"], Show(changes));
        await AssertPrerequisiteAsync("HEAD", "HEAD");
    }

    [Fact]
    public async Task Paths_stay_data()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        _git.Write("--help", "1");
        _git.Write(" space 'quote'.txt", "1");

        Assert.Equal(["A  space 'quote'.txt", "A --help"], Show(await _git.ChangesAsync()));
    }

    [Fact]
    public async Task Ignores_only_an_untracked_provider_folder()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        _git.Write(".codegraph/index.db", "1");
        _git.Write("sub/.codegraph/index.db", "1");

        Assert.Equal(["A sub/.codegraph/index.db"], Show(await _git.ChangesAsync()));

        _git.Commit();
        Assert.Empty((await _git.ChangesAsync("HEAD", "HEAD")).Files);
        _git.Write(".codegraph/index.db", "2");
        Assert.Equal(["M .codegraph/index.db"], Show(await _git.ChangesAsync()));
    }

    [Fact]
    public async Task Changes_neither_the_git_index_nor_the_branch()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        // Git now has an old file time in its index, which a normal diff or status corrects on disk.
        File.SetLastWriteTimeUtc(Path.Combine(_git.Root, "a.txt"), DateTime.UtcNow.AddHours(-1));
        var index = File.ReadAllBytes(Path.Combine(_git.Root, ".git/index"));

        var git = await _git.OpenAsync();
        var changes = await git.ReadChangeSetAsync(new ComparisonRequest("HEAD", "HEAD"), default);
        var workingTree = await git.ReadChangeSetAsync(new ComparisonRequest(), default);
        await git.ReadFingerprintAsync(workingTree, default);

        Assert.Empty(changes.Files);
        Assert.Empty(workingTree.Files);
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(_git.Root, ".git/index")));
        Assert.Equal("main", _git.Git("branch", "--show-current").Trim());
    }

    [Fact]
    public async Task Works_in_a_second_working_tree()
    {
        _git.Write("a.txt", "1");
        _git.Commit();
        var second = Path.Combine(_git.Outside, "second");
        _git.Git("worktree", "add", "-q", second, "-b", "second");
        File.WriteAllText(Path.Combine(second, "a.txt"), "2");

        var git = await _git.OpenAsync(second);

        Assert.Equal(["M a.txt"], Show(await git.ReadChangeSetAsync(new ComparisonRequest(), default)));
        Assert.Empty((await _git.ChangesAsync()).Files);
    }

    [Fact]
    public async Task Lists_project_files_on_disk_and_in_the_base()
    {
        _git.Write(".gitignore", "ignored/\n");
        _git.Write("old/Old.csproj", "");
        _git.Write("a/A.csproj", "");
        _git.Write("f/F.FSPROJ", "");
        _git.Commit();
        _git.Delete("old/Old.csproj");
        _git.Write("new/New.vbproj", "");
        _git.Write("ignored/I.csproj", "");

        var git = await _git.OpenAsync();

        Assert.Equal(["a/A.csproj", "f/F.FSPROJ", "new/New.vbproj"], await git.ReadProjectFilesAsync(default));
        Assert.Equal(["a/A.csproj", "f/F.FSPROJ", "old/Old.csproj"], (await _git.ChangesAsync()).BaseProjectFiles);
    }

    [Fact]
    public async Task The_fingerprint_changes_with_each_part_of_the_target()
    {
        _git.Write("a.txt", "1");
        _git.Write("b.txt", "1");
        _git.Commit();
        _git.Write("a.txt", "2");
        var git = await _git.OpenAsync();
        var changes = await git.ReadChangeSetAsync(new ComparisonRequest(), default);
        var seen = new HashSet<string> { await git.ReadFingerprintAsync(changes, default) };

        Assert.Contains(await git.ReadFingerprintAsync(changes, default), seen);

        _git.Write("a.txt", "3");
        Assert.True(seen.Add(await git.ReadFingerprintAsync(changes, default)));
        _git.Write("b.txt", "2");
        Assert.True(seen.Add(await git.ReadFingerprintAsync(changes, default)));
        _git.Write("c.txt", "1");
        Assert.True(seen.Add(await git.ReadFingerprintAsync(changes, default)));
        _git.Commit();
        Assert.True(seen.Add(await git.ReadFingerprintAsync(changes, default)));
    }

    private async Task AssertPrerequisiteAsync(string? from, string? head = null, bool mergeBase = false)
    {
        var error = await Assert.ThrowsAsync<ImpactException>(() => _git.ChangesAsync(from, head, mergeBase));
        Assert.Equal(ImpactExitCode.Prerequisite, error.ExitCode);
    }
}
