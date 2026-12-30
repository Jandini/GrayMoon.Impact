using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class IndexIntegrationTests
{
    [Fact]
    public async Task Records_and_selects_individual_CSharp_and_JavaScript_dependencies_with_inherited_test_attributes()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        git.Write("app/App.csproj", Library());
        git.Write("app/Number.cs", "namespace Demo; public static class Number { public static int Get() => 1; }");
        git.Write("app/data.js", "one");
        git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        git.Write("tests/Tests.cs", """
            namespace Demo;
            public class CustomFactAttribute : Xunit.FactAttribute { }
            public sealed class DerivedFactAttribute : CustomFactAttribute { }
            public class CustomTheoryAttribute : Xunit.TheoryAttribute { }
            public sealed class DerivedTheoryAttribute : CustomTheoryAttribute { }

            public class Tests
            {
                [DerivedFact] public void Dependent() => Xunit.Assert.Equal(1, Number.Get());
                [DerivedTheory]
                [Xunit.InlineData("one", 1)]
                [Xunit.InlineData("one", 2)]
                public void Reader(string expected, int row) => Xunit.Assert.Equal(expected,
                    System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "../../../../app/data.js")));
                [Xunit.Fact] public void Independent() => Xunit.Assert.True(true);
            }
            """);
        git.Commit();
        var gate = new ProcessGate();
        try
        {
            var recorded = await new IndexBuilder(gate).BuildAsync(git.Root, "Debug", null, default);
            Assert.Equal(1, recorded.Recorded);
            Assert.Equal(3, recorded.Tests);
            var index = IndexStore.Read(git.Root, "Debug");
            Assert.NotNull(index);
            var project = Assert.Single(index.Recordings);
            Assert.Equal(["Demo.Tests.Reader"], project.Dependencies["app/data.js"].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(["Demo.Tests.Dependent"], project.Dependencies["app/Number.cs"].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(0, project.UncertainCount);
            Assert.Equal(2, project.Counts[Array.IndexOf(project.Names, "Demo.Tests.Reader")]);
            Assert.Contains("Demo.Tests.Reader", project.Theories.Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(3, project.Dependencies["tests/Tests.cs"].Count);

            git.Write("app/data.js", "two");
            var report = await new ImpactPipeline(gate).ExecuteAsync(
                new ImpactRequest(ImpactMode.Run, new AnalysisRequest(git.Root) { AllowChanges = true })
                { UseRecordedIndex = true }, default);
            Assert.NotNull(report.Analysis);
            Assert.True(report.Analysis.Plan.MethodSelections.TryGetValue("tests/Tests.csproj", out var selection),
                string.Join("\n", report.Analysis.Warnings.Select(w => w.Message)) + "\n" + report.Error);
            Assert.NotNull(selection);
            Assert.Equal("Demo.Tests.Reader", Assert.Single(selection.Methods).Key);
            Assert.Equal(ImpactOutcome.TestsFailed, report.Outcome);
            var executed = Assert.Single(report.Runs!).Tests;
            Assert.Equal(2, executed.Count);
            Assert.All(executed, row => Assert.Equal("Demo.Tests.Reader", TestIdentity.Method(row)));

            git.Write("app/data.js", "one");
            git.Write("app/Number.cs", "namespace Demo; public static class Number { public static int Get() => 2; }");
            var plan = await new ImpactPipeline(gate).ExecuteAsync(
                new ImpactRequest(ImpactMode.Analyze, new AnalysisRequest(git.Root)) { UseRecordedIndex = true }, default);
            Assert.Equal("Demo.Tests.Dependent", Assert.Single(Assert.Single(plan.Analysis!.Plan.MethodSelections).Value.Methods).Key);
        }
        finally { var path = IndexStore.Location(git.Root, "Debug"); if (File.Exists(path)) File.Delete(path); }
    }
}
