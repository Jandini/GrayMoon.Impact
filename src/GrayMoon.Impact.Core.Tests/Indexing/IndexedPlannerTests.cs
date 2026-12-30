using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class IndexedPlannerTests
{
    private static DependencyIndex Index => new(IndexStore.Version, "/repo", "base", "Debug", ["tests/T.csproj"],
        [RecordedProject.FromNames("tests/T.csproj", new() { ["N.T.A"] = 1, ["N.T.B"] = 1 },
            new() { ["app/Number.cs"] = ["N.T.A"], ["app/js"] = ["N.T.B"] }, [])]);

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
    public void Unknown_or_structural_file_changes_require_fallback()
    {
        Assert.Null(IndexedPlanner.Select(Index, Change("app/unknown.cs")));
        Assert.Null(IndexedPlanner.Select(Index, Change("app/Number.cs", ChangeKind.Deleted)));
        Assert.Null(IndexedPlanner.Select(Index, Change("app/new.cs", ChangeKind.Added)));
    }
}
