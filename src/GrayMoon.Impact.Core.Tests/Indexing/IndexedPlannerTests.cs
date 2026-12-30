using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class IndexedPlannerTests
{
    private static DependencyIndex Index => new(IndexStore.Version, "/repo", "base", "Debug", ["tests/T.csproj"],
        [RecordedProject.FromNames("tests/T.csproj", new() { ["N.T.A"] = 1, ["N.T.B"] = 1 },
            new() { ["app/Number.cs"] = ["N.T.A"], ["app/js/"] = ["N.T.B"] }, [])]);

    private static ChangeSet Change(string path, ChangeKind kind = ChangeKind.Modified) =>
        new(new("base", "base", true, false), [new(path, kind)], []);

    [Fact]
    public void Recorded_directory_dependencies_match_descendants()
    {
        var plan = IndexedPlanner.Select(Index, Change("app/js/layout.js"));
        Assert.NotNull(plan);
        Assert.Equal("N.T.B", Assert.Single(Assert.Single(plan.Plan.MethodSelections).Value.Methods).Key);
    }

    [Fact]
    public void Exact_directory_observation_does_not_match_descendants()
    {
        var p = RecordedProject.FromNames("tests/T.csproj", new() { ["N.T.A"] = 1, ["N.T.B"] = 1 },
            new() { ["app"] = ["N.T.B"], ["app/Number.cs"] = ["N.T.A"] }, []);
        var index = new DependencyIndex(IndexStore.Version, "/repo", "base", "Debug", [p.Project], [p]);
        var plan = IndexedPlanner.Select(index, Change("app/Number.cs"));
        Assert.NotNull(plan);
        Assert.Equal("N.T.A", Assert.Single(Assert.Single(plan.Plan.MethodSelections).Value.Methods).Key);
    }

    [Fact]
    public void Unknown_or_structural_file_changes_require_fallback()
    {
        Assert.Null(IndexedPlanner.Select(Index, Change("app/unknown.cs")));
        Assert.Null(IndexedPlanner.Select(Index, Change("app/Number.cs", ChangeKind.Deleted)));
        Assert.Null(IndexedPlanner.Select(Index, Change("app/new.cs", ChangeKind.Added)));
    }
    [Fact]
    public void Managed_changes_isolate_project_ownership_but_resources_remain_conservative()
    {
        var a = RecordedProject.FromNames("a.csproj", new() { ["N.A.Direct"] = 1, ["N.A.Other"] = 1 },
            new() { ["app/Service.cs"] = ["N.A.Direct"] }, []);
        var b = RecordedProject.FromNames("b.csproj", new() { ["N.B.Unknown"] = 1 },
            new() { ["worker/Worker.cs"] = ["N.B.Unknown"] }, ["N.B.Unknown"]);
        var index = new DependencyIndex(IndexStore.Version, "/repo", "base", "Debug", [a.Project, b.Project], [a, b]);
        var plan = IndexedPlanner.Select(index, Change("app/Service.cs"));
        Assert.NotNull(plan);
        Assert.Equal(a.Project, Assert.Single(plan.Plan.Projects).Path);
        Assert.Equal("N.A.Direct", Assert.Single(Assert.Single(plan.Plan.MethodSelections).Value.Methods).Key);
    }
}
