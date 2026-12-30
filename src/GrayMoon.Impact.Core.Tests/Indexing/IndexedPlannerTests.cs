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
    public void Large_candidate_sets_retain_method_selection()
    {
        var names = Enumerable.Range(0, 250).Select(i => "N.T.M" + i.ToString("D3") + new string('X', 60)).ToArray();
        var tests = names.ToDictionary(name => name, _ => 1, StringComparer.Ordinal);
        tests.Add("N.T.Excluded", 1);
        var project = RecordedProject.FromNames("tests/T.csproj", tests,
            new() { ["app/Number.cs"] = names }, []);
        var index = new DependencyIndex(IndexStore.Version, "/repo", "base", "Debug", [project.Project], [project]);
        var result = IndexedPlanner.Select(index, Change("app/Number.cs"));
        Assert.NotNull(result);
        var selection = Assert.Single(result.Plan.MethodSelections).Value;
        Assert.Equal(names.Length, selection.Methods.Count);
        Assert.True(selection.Filter.Length > 15000);
        Assert.DoesNotContain("N.T.Excluded", selection.Methods.Keys);
    }

    [Fact]
    public void Observed_source_reads_outside_compilation_closure_do_not_widen_managed_uncertainty()
    {
        var p = RecordedProject.FromNames("tests/T.csproj", new() { ["N.T.A"] = 1, ["N.T.B"] = 1 },
            new() { ["app/Number.cs"] = ["N.T.A"] }, ["N.T.B"]);
        var resourceReader = new RecordedProject(p.Project, p.Names, p.Counts, p.Dependencies,
            p.Uncertain, p.Theories, sources: ["worker/Worker.cs"]);
        var index = new DependencyIndex(IndexStore.Version, "/repo", "base", "Debug", [p.Project], [resourceReader]);
        var result = IndexedPlanner.Select(index, Change("app/Number.cs"));
        Assert.NotNull(result);
        Assert.Equal("N.T.A", Assert.Single(Assert.Single(result.Plan.MethodSelections).Value.Methods).Key);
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
