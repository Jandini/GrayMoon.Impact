using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Tests.Selection;

/// <summary>
/// The rules GI-10 to GI-15 and GI-17 for this graph: App.Tests refers to App, App refers to Lib, Lib.Tests refers to
/// Lib. App and Lib have a linked file each. Tool has no tests. Other is outside the project scope.
/// </summary>
public sealed class ProjectSelectorTests
{
    private static readonly ProjectGraph Graph = new(
        [
            Create("src/App/App.csproj", ["src/App/Code.cs", "shared/One.cs", "src/Lib/Linked.cs"], "src/Lib/Lib.csproj"),
            Create("src/Lib/Lib.csproj", ["src/Lib/Code.cs", "src/Lib/Linked.cs", "docs/embedded.md"]),
            Create("src/Tool/Tool.csproj", ["src/Tool/Code.cs"]),
            Create("test/App.Tests/App.Tests.csproj", ["test/App.Tests/T.cs"], "src/App/App.csproj") with { IsTestProject = true },
            Create("test/Lib.Tests/Lib.Tests.csproj", ["test/Lib.Tests/T.cs"], "src/Lib/Lib.csproj") with { IsTestProject = true },
        ],
        ["other/Other.csproj"],
        []);

    private static readonly string[] BaseProjects =
        [.. Graph.Projects.Select(project => project.Path), "other/Other.csproj", "old/Old.csproj"];

    private static Project Create(string path, string[] items, params string[] references) =>
        new(path, items.ToHashSet(RepoPath.Comparer), references, IsTestProject: false, UsesMtp: false);

    private static TestPlan Select(params ChangedFile[] files) =>
        new ProjectSelector(Graph).Select(new ChangeSet(new Comparison("b", "h", true, false), files, BaseProjects));

    private static string Names(TestPlan plan) => string.Join(' ', plan.Projects.Select(project => RepoPath.NameOf(project.Folder)));

    [Theory]
    [InlineData("src/App/Code.cs", "App.Tests")]
    [InlineData("src/Lib/Code.cs", "App.Tests Lib.Tests")]
    [InlineData("shared/One.cs", "App.Tests")]
    [InlineData("test/Lib.Tests/T.cs", "Lib.Tests")]
    [InlineData("test/Lib.Tests/data/new.json", "Lib.Tests")]
    [InlineData("test/Lib.Tests/Lib.Tests.csproj", "Lib.Tests")]
    [InlineData("src/App/README.md", "App.Tests")]
    [InlineData("src/App/LICENSE", "App.Tests")]
    [InlineData("docs/embedded.md", "App.Tests Lib.Tests")]
    public void Selects_the_test_projects_in_the_closure_of_the_owners(string path, string expected)
    {
        var plan = Select(new ChangedFile(path, ChangeKind.Modified));

        Assert.False(plan.IsFullSuite);
        Assert.Equal(expected, Names(plan));
        Assert.Equal(FileEffect.Tests, Assert.Single(plan.Files).Effect);
    }

    [Theory]
    [InlineData("global.json", ReasonCodes.CentralFile)]
    [InlineData("src/App/NuGet.Config", ReasonCodes.CentralFile)]
    [InlineData(".editorconfig", ReasonCodes.CentralFile)]
    [InlineData("src/.globalconfig", ReasonCodes.CentralFile)]
    [InlineData("Directory.Build.PROPS", ReasonCodes.CentralFile)]
    [InlineData("LICENSE.props", ReasonCodes.CentralFile)]
    [InlineData("build/x.targets", ReasonCodes.CentralFile)]
    [InlineData("All.sln", ReasonCodes.CentralFile)]
    [InlineData("All.slnx", ReasonCodes.CentralFile)]
    [InlineData("All.slnf", ReasonCodes.CentralFile)]
    [InlineData("build.ps1", ReasonCodes.NoOwner)]
    [InlineData("docs/README.MD", ReasonCodes.NoOwner)]
    [InlineData("docs/license", ReasonCodes.NoOwner)]
    [InlineData("LICENSE/tool.ps1", ReasonCodes.NoOwner)]
    [InlineData("old/notes.md", ReasonCodes.NoOwner)]
    [InlineData("other/Code.cs", ReasonCodes.OwnerOutsideScope)]
    [InlineData("other/README.md", ReasonCodes.OwnerOutsideScope)]
    [InlineData("other/Other.csproj", ReasonCodes.OwnerOutsideScope)]
    public void Selects_the_full_suite_when_the_owners_are_not_certain(string path, string code)
    {
        var plan = Select(new ChangedFile("src/App/Code.cs", ChangeKind.Modified), new ChangedFile(path, ChangeKind.Modified));

        Assert.True(plan.IsFullSuite);
        Assert.Equal("App.Tests Lib.Tests", Names(plan));
        Assert.Equal([new SelectionReason(code, path)], plan.FullSuiteReasons);
    }

    [Fact]
    public void A_submodule_and_a_deleted_project_file_select_the_full_suite()
    {
        var plan = Select(
            new ChangedFile("old/Old.csproj", ChangeKind.Deleted),
            new ChangedFile("src/App/module", ChangeKind.Modified, IsSubmodule: true));

        Assert.Equal([ReasonCodes.ProjectDeleted, ReasonCodes.SubmoduleChanged], plan.FullSuiteReasons.Select(reason => reason.Code));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/guide.md")]
    [InlineData("LICENSE")]
    [InlineData("LICENSE-MIT.txt")]
    public void An_inert_file_selects_no_test(string path)
    {
        var plan = Select(new ChangedFile(path, ChangeKind.Modified), new ChangedFile("src/Tool/Code.cs", ChangeKind.Modified));

        Assert.False(plan.IsFullSuite);
        Assert.Empty(plan.Projects);
        Assert.Equal([FileEffect.Inert, FileEffect.NoTests], plan.Files.Select(file => file.Effect));
        Assert.Equal(["src/Tool/Tool.csproj"], plan.Files[1].Owners);
    }

    [Theory]
    [InlineData("src/Lib/Gone.cs")]
    [InlineData("src/App/Gone.cs")]
    [InlineData("old/Gone.cs")]
    [InlineData("shared/Gone.cs")]
    [InlineData("src/App/Part/Gone.cs")]
    public void Deleted_files_require_historical_ownership_or_the_full_suite(string path)
    {
        var plan = Select(new ChangedFile(path, ChangeKind.Deleted));

        Assert.True(plan.IsFullSuite);
        Assert.Equal("App.Tests Lib.Tests", Names(plan));
        Assert.Equal([new SelectionReason(ReasonCodes.HistoricalOwnershipUnknown, path)], plan.FullSuiteReasons);
    }

    [Fact]
    public void References_in_a_circle_end()
    {
        var graph = new ProjectGraph([Create("a/A.csproj", [], "b/B.csproj"), Create("b/B.csproj", [], "a/A.csproj") with { IsTestProject = true }], [], []);

        var plan = new ProjectSelector(graph).Select(new ChangeSet(new Comparison("b", "h", true, false), [new ChangedFile("a/x.cs", ChangeKind.Added)], []));

        Assert.Equal("b", Names(plan));
    }
}
