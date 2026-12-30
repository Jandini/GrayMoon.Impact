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
        // These types have no ordinary source-bearing method on their outer
        // type; the compiler emits the relevant sequence points on MoveNext.
        git.Write("app/AsyncOnly.cs", """
            namespace Demo;
            public static class AsyncOnly
            {
                public static async System.Threading.Tasks.Task<int> ReadAsync()
                {
                    await System.Threading.Tasks.Task.Yield();
                    return 42;
                }
            }
            """);
        git.Write("app/IteratorOnly.cs", """
            namespace Demo;
            public static class IteratorOnly
            {
                public static System.Collections.Generic.IEnumerable<int> Read()
                {
                    yield return 42;
                }
            }
            """);
        git.Write("app/AsyncIteratorOnly.cs", """
            namespace Demo;
            public static class AsyncIteratorOnly
            {
                public static async System.Collections.Generic.IAsyncEnumerable<int> ReadAsync()
                {
                    await System.Threading.Tasks.Task.Yield();
                    yield return 42;
                }
            }
            """);
        git.Write("app/Partial.Sync.cs", "namespace Demo; public static partial class PartialService { public static int Read() => 1; }");
        git.Write("app/Partial.Async.cs", """
            namespace Demo;
            public static partial class PartialService
            {
                public static async System.Threading.Tasks.Task<int> ReadAsync()
                {
                    await System.Threading.Tasks.Task.Yield();
                    return 42;
                }
            }
            """);
        git.Write("app/Collection.cs", """
            namespace Demo;
            [System.Runtime.CompilerServices.InlineArray(4)]
            public struct Buffer { private int _element0; }
            public static class Collection
            {
                public static System.Collections.Generic.IReadOnlyList<int> Create() => [1, 2, 3];
                public static string Anonymous() => new { Value = 42 }.ToString();
                public static int Get()
                {
                    Buffer buffer = default;
                    buffer[0] = 1;
                    System.ReadOnlySpan<int> span = buffer;
                    return span[0];
                }
            }
            """);
        git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        git.Write("tests/Tests.cs", """
            namespace Demo;
            public class CustomFactAttribute : Xunit.FactAttribute { }
            public sealed class DerivedFactAttribute : CustomFactAttribute { }
            public class CustomTheoryAttribute : Xunit.TheoryAttribute { }
            public sealed class DerivedTheoryAttribute : CustomTheoryAttribute { }

            public class Tests
            {
                [DerivedFact] public void Dependent() { Xunit.Assert.Equal(1, Number.Get()); Xunit.Assert.Equal(1, PartialService.Read()); }
                [DerivedTheory]
                [Xunit.InlineData("one", 1)]
                [Xunit.InlineData("one", 2)]
                public void Reader(string expected, int row)
                {
                    var app = System.IO.Path.Combine(System.AppContext.BaseDirectory, "../../../../app");
                    Xunit.Assert.True(System.IO.Directory.Exists(app));
                    Xunit.Assert.Equal(expected, System.IO.File.ReadAllText(System.IO.Path.Combine(app, "data.js"), System.Text.Encoding.UTF8));
                    _ = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux);
                    _ = System.Reflection.Emit.OpCodes.Nop.Value;
                }
                [Xunit.Fact] public async System.Threading.Tasks.Task Independent()
                {
                    Xunit.Assert.Equal(1, Collection.Get());
                    Xunit.Assert.Equal(3, Collection.Create().Count);
                    Xunit.Assert.Contains("42", Collection.Anonymous());
                    Xunit.Assert.Equal(42, await AsyncOnly.ReadAsync());
                    Xunit.Assert.Equal(42, System.Linq.Enumerable.Single(IteratorOnly.Read()));
                    await foreach (var value in AsyncIteratorOnly.ReadAsync()) Xunit.Assert.Equal(42, value);
                    Xunit.Assert.Equal(42, await PartialService.ReadAsync());
                }
            }
            """);
        git.Commit();
        var gate = new ProcessGate();
        try
        {
            var events = new List<IndexRecordingProgress>();
            var recorded = await new IndexBuilder(gate).BuildAsync(git.Root, "Debug", null, default, events.Add);
            Assert.Equal(IndexRecordingPhase.Discovering, events[0].Phase);
            Assert.Equal(IndexRecordingPhase.Completed, events[^1].Phase);
            Assert.Equal(1, events[^1].RecordedProjects);
            Assert.Equal(3, events[^1].RecordedMethods);
            Assert.Contains(events, e => e.Phase == IndexRecordingPhase.Weaving);
            Assert.Contains(events, e => e.Phase == IndexRecordingPhase.RecordingTests && e.CasesCompleted > 0);
            Assert.Contains(events, e => e.Phase == IndexRecordingPhase.Reconciling);
            Assert.Equal(1, recorded.Recorded);
            Assert.Equal(3, recorded.Tests);
            var index = IndexStore.Read(git.Root, "Debug");
            Assert.NotNull(index);
            var project = Assert.Single(index.Recordings);
            Assert.Equal(["Demo.Tests.Reader"], project.Dependencies["app/data.js"].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(["Demo.Tests.Dependent"], project.Dependencies["app/Number.cs"].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(["Demo.Tests.Independent"], project.Dependencies["app/Collection.cs"].Ids(project.TestCount).Select(id => project.Names[id]));
            foreach (var source in new[] { "app/AsyncOnly.cs", "app/IteratorOnly.cs", "app/AsyncIteratorOnly.cs", "app/Partial.Async.cs" })
                Assert.Equal(["Demo.Tests.Independent"], project.Dependencies[source].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(["Demo.Tests.Dependent"], project.Dependencies["app/Partial.Sync.cs"].Ids(project.TestCount).Select(id => project.Names[id]));
            Assert.Equal(0, project.UncertainCount);
            Assert.Equal(0, project.ResourceUncertainCount);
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

            git.Write("app/Number.cs", "namespace Demo; public static class Number { public static int Get() => 1; }");
            git.Write("app/AsyncOnly.cs", """
                namespace Demo;
                public static class AsyncOnly
                {
                    public static async System.Threading.Tasks.Task<int> ReadAsync()
                    {
                        await System.Threading.Tasks.Task.Yield();
                        return 40 + 2;
                    }
                }
                """);
            var asyncRun = await new ImpactPipeline(gate).ExecuteAsync(
                new ImpactRequest(ImpactMode.Run, new AnalysisRequest(git.Root) { AllowChanges = true })
                { UseRecordedIndex = true }, default);
            Assert.Equal(ImpactOutcome.Passed, asyncRun.Outcome);
            Assert.Equal("Demo.Tests.Independent",
                Assert.Single(Assert.Single(asyncRun.Analysis!.Plan.MethodSelections).Value.Methods).Key);
            Assert.Equal("Demo.Tests.Independent", TestIdentity.Method(Assert.Single(Assert.Single(asyncRun.Runs!).Tests)));
        }
        finally { var path = IndexStore.Location(git.Root, "Debug"); if (File.Exists(path)) File.Delete(path); }
    }
    [Fact]
    public async Task Scoped_static_initialization_and_fixtures_do_not_poison_unrelated_tests()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        git.Write("app/App.csproj", Library());
        git.Write("app/StaticHelper.cs", "namespace Demo; public static class StaticHelper { public static int Read() => 42; }");
        git.Write("app/StaticThing.cs", "namespace Demo; public static class StaticThing { public static readonly int Value = StaticHelper.Read(); public static int Get() => Value; }");
        git.Write("app/fixture.txt", "fixture");
        git.Write("app/FixtureDependency.cs", "namespace Demo; public static class FixtureDependency { public static int Read() => 7; }");
        git.Write("app/Unrelated.cs", "namespace Demo; public static class Unrelated { public static int Read() => 1; }");
        git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        git.Write("tests/Tests.cs", """
            namespace Demo;
            public sealed class Fixture
            {
                public Fixture() { Value = FixtureDependency.Read(); using var stream = System.IO.File.Open(System.IO.Path.Combine(System.AppContext.BaseDirectory, "../../../../app/fixture.txt"), System.IO.FileMode.Open); }
                public int Value { get; }
                public void Throw() => throw new System.InvalidOperationException();
            }
            public sealed class FixtureTests(Fixture fixture) : Xunit.IClassFixture<Fixture>
            {
                [Xunit.Fact] public void First() { Xunit.Assert.Throws<System.InvalidOperationException>(fixture.Throw); Xunit.Assert.Equal(7, fixture.Value); }
                [Xunit.Fact] public void Second() => Xunit.Assert.Equal(7, fixture.Value);
            }
            public sealed class StaticTests
            {
                [Xunit.Fact] public void Field() => Xunit.Assert.Equal(42, StaticThing.Value);
                [Xunit.Fact] public void Method() => Xunit.Assert.Equal(42, StaticThing.Get());
                [Xunit.Fact] public void Independent() => Xunit.Assert.Equal(1, Unrelated.Read());
            }
            """);
        git.Commit();
        try
        {
            var result = await new IndexBuilder(new ProcessGate()).BuildAsync(git.Root, "Debug", null, default);
            Assert.True(result.Recorded == 1, string.Join("\n", result.Warnings));
            var index = IndexStore.Read(git.Root, "Debug");
            Assert.NotNull(index);
            var project = Assert.Single(index.Recordings);
            string[] Methods(string file) => project.Dependencies[file].Ids(project.TestCount).Select(id => project.Names[id]).ToArray();
            Assert.Equal(["Demo.StaticTests.Field", "Demo.StaticTests.Method"], Methods("app/StaticHelper.cs"));
            Assert.Equal(["Demo.FixtureTests.First", "Demo.FixtureTests.Second"], Methods("app/FixtureDependency.cs"));
            Assert.Equal(["Demo.StaticTests.Independent"], Methods("app/Unrelated.cs"));
            Assert.Equal(0, project.UncertainCount);
            Assert.Equal(["Demo.FixtureTests.First", "Demo.FixtureTests.Second"],
                project.ResourceUncertain.Ids(project.TestCount).Select(id => project.Names[id]));
        }
        finally { var path = IndexStore.Location(git.Root, "Debug"); if (File.Exists(path)) File.Delete(path); }
    }
}
