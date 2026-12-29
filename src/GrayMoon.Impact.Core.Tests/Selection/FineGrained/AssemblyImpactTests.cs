using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Selection.FineGrained;

namespace GrayMoon.Impact.Core.Tests.Selection.FineGrained;

public sealed class AssemblyImpactTests
{
    private static AssemblyImpact.Snapshot Snapshot(string body, bool newEdge = true) => new(
        new(StringComparer.Ordinal) { ["app!Changed"] = body, ["app!Bridge"] = "same", ["tests!A"] = "same", ["tests!B"] = "same" },
        new(StringComparer.Ordinal) { ["app!Type"] = "same" },
        new(StringComparer.Ordinal)
        {
            ["app!Changed"] = newEdge ? ["app!Bridge"] : [],
            ["app!Bridge"] = ["tests!A"],
        },
        new(StringComparer.Ordinal)
        {
            ["N.T.A"] = new("N.T.A", "tests!A", false),
            ["N.T.B"] = new("N.T.B", "tests!B", true),
        },
        new(StringComparer.Ordinal),
        new(StringComparer.Ordinal));

    [Fact]
    public void Reverse_graph_reaches_only_the_dependent_test()
    {
        var selection = AssemblyImpact.Compare(Snapshot("old"), Snapshot("new"));
        Assert.NotNull(selection);
        Assert.Equal("N.T.A", Assert.Single(selection.Tests).Name);
    }

    [Fact]
    public void The_old_graph_is_not_discarded()
    {
        var selection = AssemblyImpact.Compare(Snapshot("old"), Snapshot("new", newEdge: false));
        Assert.NotNull(selection);
        Assert.Equal("N.T.A", Assert.Single(selection.Tests).Name);
    }

    [Fact]
    public void Dynamic_boundary_is_conservatively_included()
    {
        var current = Snapshot("new");
        current.Uncertain.Add("tests!B");
        var selection = AssemblyImpact.Compare(Snapshot("old"), current);
        Assert.NotNull(selection);
        Assert.Equal(2, selection.Tests.Count);
    }

    [Fact]
    public void Structural_changes_and_unexplained_changes_require_fallback()
    {
        var old = Snapshot("old");
        var current = Snapshot("new");
        current.Shapes["app!Type"] = "different";
        Assert.Null(AssemblyImpact.Compare(old, current));
        Assert.Null(AssemblyImpact.Compare(old, old));
    }

    [Fact]
    public void Discovery_must_match_all_methods()
    {
        var current = Snapshot("new");
        var selected = AssemblyImpact.Compare(Snapshot("old"), current)!;
        Assert.Null(FineGrainedPlanner.CreateFilter(current, selected, ["N.T.A", "Unexpected"]));
        Assert.Null(FineGrainedPlanner.CreateFilter(current, selected, ["N.T.A"]));
        var filter = FineGrainedPlanner.CreateFilter(current, selected, ["N.T.A", "N.T.B(x: 1)", "N.T.B(x: 2)"]);
        Assert.NotNull(filter);
        Assert.Equal("FullyQualifiedName=N.T.A", filter.Filter);
        Assert.Equal(2, filter.DiscoveredMethods);
    }

    [Fact]
    public void Filtered_results_must_include_expected_method_rows()
    {
        var selection = new MethodSelection("filter", new Dictionary<string, int> { ["N.T.B"] = 2 }, 2);
        var row = new TestResult("N.T.B(x: 1)", "N.T", TestResultStatus.Passed, null) { MethodName = "B" };
        var run = new ProjectRun("tests.csproj", ProjectRunStatus.Passed, 0, new(1, 1, 0, 0), [row], null, TimeSpan.Zero, "");
        Assert.Equal(ProjectRunStatus.RunnerFailed, TestRunner.VerifySelection(run, selection).Status);
        Assert.Equal(ProjectRunStatus.Passed, TestRunner.VerifySelection(run with
        {
            Tests = [row, row with { Name = "N.T.B(x: 2)" }],
            Counts = new(2, 2, 0, 0),
        }, selection).Status);
    }
}
