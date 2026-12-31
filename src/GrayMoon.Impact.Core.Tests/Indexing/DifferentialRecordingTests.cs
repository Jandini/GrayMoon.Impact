using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class DifferentialRecordingTests
{
    [Fact]
    public async Task One_execution_maintains_dirty_generations_retains_edges_and_adopts_committed_inputs()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        git.Write("app/App.csproj", Library());
        git.Write("app/A.cs", "public static class A { public static int Get() => 1; }");
        git.Write("app/B.cs", "public static class B { public static int Get() => 2; }");
        git.Write("app/C.cs", "public static class C { public static int Get() => 3; }");
        git.Write("app/data.js", "one");
        git.Write("tests/Tests.csproj", Library(XunitOnVsTest + Reference("../app/App.csproj")));
        git.Write("tests/Tests.cs", """
            public class Tests
            {
                [Xunit.Fact] public void Alpha() => Xunit.Assert.True(A.Get() > 0);
                [Xunit.Fact] public void Beta() => Xunit.Assert.True(B.Get() > 0);
                [Xunit.Fact] public void Gamma() => Xunit.Assert.True(C.Get() > 0);
                [Xunit.Fact] public void Script() => Xunit.Assert.NotEmpty(System.IO.File.ReadAllText(
                    System.IO.Path.Combine(System.AppContext.BaseDirectory, "../../../../app/data.js")));
            }
            """);
        var original = git.Commit();
        var gate = new CountingGate();
        var file = IndexStore.Location(git.Root, "Debug");
        var child = Path.Combine(git.Outside, "child");
        var childCreated = false;
        try
        {
            await new IndexBuilder(gate).BuildAsync(git.Root, "Debug", null, default);
            var baseline = IndexStore.Read(git.Root, "Debug")!;
            Assert.NotNull(baseline.Generation);
            var status = await IndexStatusReader.ReadAsync(gate, await git.OpenAsync(), baseline, default);
            Assert.NotNull(status);
            Assert.Equal(baseline.Generation.Id, status.Id);
            Assert.True(status.EnvironmentMatches);
            Assert.Null(status.ComparisonError);
            Assert.Equal(0, status.PendingInputs);
            Assert.Equal(0L, status.SkippedRows);
            Assert.Single(gate.VsTest);
            Assert.NotEmpty(Assert.Single(baseline.Recordings).StructureSignature);
            gate.VsTest.Clear();

            // A sibling worktree can adopt an exact clean baseline without
            // executing any tests or writing during read-only analysis.
            git.Git("worktree", "add", "--detach", child, original);
            childCreated = true;
            var childRoot = (await git.OpenAsync(child)).Root;
            Assert.Null(IndexStore.Read(childRoot, "Debug"));
            var preview = await Execute(childRoot, ImpactMode.Analyze);
            Assert.Contains(preview.Analysis!.Warnings, w => w.Message.Contains("sibling worktree", StringComparison.Ordinal));
            Assert.Null(IndexStore.Read(childRoot, "Debug"));
            var adopted = await Execute(childRoot);
            Assert.Equal(ImpactOutcome.NoChange, adopted.Outcome);
            Assert.NotNull(IndexStore.Read(childRoot, "Debug"));
            Assert.Empty(gate.VsTest);
            Assert.Equal(baseline.Generation!.Id, IndexStore.Read(git.Root, "Debug")!.Generation!.Id);

            git.Write("app/A.cs", "public static class A { public static int Get() => B.Get(); }");
            var pendingStatus = await IndexStatusReader.ReadAsync(gate, await git.OpenAsync(), baseline, default);
            Assert.Equal(1, pendingStatus!.PendingInputs);
            Assert.Empty(gate.VsTest);
            var first = await Execute(git.Root);
            AssertPassed(first);
            Assert.Equal("Tests.Alpha", TestIdentity.Method(Assert.Single(Assert.Single(first.Runs!).Tests)));
            Assert.Single(gate.VsTest);
            var current = IndexStore.Read(git.Root, "Debug")!;
            Assert.NotEqual(baseline.Generation.Id, current.Generation!.Id);
            Assert.Equal(original, current.Commit);
            Assert.Equal("app/A.cs", Assert.Single(current.Generation.Inputs).Path);
            Assert.Equal(["Tests.Alpha", "Tests.Beta"], Consumers(current, "app/B.cs"));
            Assert.Equal(["Tests.Gamma"], Consumers(current, "app/C.cs"));
            Assert.Equal(["Tests.Script"], Consumers(current, "app/data.js"));

            // No changes since the dirty generation: no duplicate execution.
            gate.VsTest.Clear();
            var unchanged = await Execute(git.Root);
            Assert.Equal(ImpactOutcome.NoChange, unchanged.Outcome);
            Assert.Empty(gate.VsTest);
            Assert.Equal(current.Generation.Id, IndexStore.Read(git.Root, "Debug")!.Generation!.Id);

            git.Write("app/B.cs", "public static class B { public static int Get() => 4; }");
            var second = await Execute(git.Root);
            AssertPassed(second);
            Assert.Single(gate.VsTest);
            Assert.Equal(["Tests.Alpha", "Tests.Beta"], Assert.Single(second.Runs!).Tests.Select(TestIdentity.Method).Order(StringComparer.Ordinal));
            var updated = IndexStore.Read(git.Root, "Debug")!;
            Assert.Equal(2, updated.Generation!.Inputs.Length);

            // A failed run cannot advance the input cursor, even when it
            // executes the correct subset; preserve the exact prior bytes.
            gate.VsTest.Clear();
            var priorBytes = File.ReadAllBytes(file);
            git.Write("app/B.cs", "public static class B { public static int Get() => 0; }");
            var failed = await Execute(git.Root);
            Assert.Equal(ImpactOutcome.TestsFailed, failed.Outcome);
            Assert.Contains(failed.Analysis!.Warnings, w => w.Code == "differential-index-pending");
            Assert.Equal(priorBytes, File.ReadAllBytes(file));
            Assert.Single(gate.VsTest);

            // Restore the last tested dirty value, commit it and advance the
            // clean anchor without re-executing an identical snapshot.
            git.Write("app/B.cs", "public static class B { public static int Get() => 4; }");
            var committed = git.Commit("same tested contents");
            gate.VsTest.Clear();
            var adoptedCommit = await Execute(git.Root);
            Assert.Equal(ImpactOutcome.NoChange, adoptedCommit.Outcome);
            Assert.Empty(gate.VsTest);
            var committedIndex = IndexStore.Read(git.Root, "Debug")!;
            Assert.Equal(committed, committedIndex.Commit);
            Assert.Empty(committedIndex.Generation!.Inputs);

            // Dirty reversion must remain a delta even though the file no
            // longer differs from the anchor according to Git.
            git.Write("app/data.js", "two");
            var resource = await Execute(git.Root);
            AssertPassed(resource);
            Assert.Equal("Tests.Script", TestIdentity.Method(Assert.Single(Assert.Single(resource.Runs!).Tests)));
            git.Write("app/data.js", "one");
            gate.VsTest.Clear();
            var reverted = await Execute(git.Root);
            AssertPassed(reverted);
            Assert.Equal("Tests.Script", TestIdentity.Method(Assert.Single(Assert.Single(reverted.Runs!).Tests)));
            Assert.Single(gate.VsTest);

            // A test definition change is structural: record all tests once
            // and replace the project method dictionary, including new tests.
            git.Write("tests/Tests.cs", git.Read("tests/Tests.cs") +
                "\npublic class AddedTests { [Xunit.Fact] public void NewTest() => Xunit.Assert.True(true); }");
            gate.VsTest.Clear();
            var structural = await Execute(git.Root);
            AssertPassed(structural);
            Assert.Single(gate.VsTest);
            Assert.Empty(structural.Analysis!.Plan.MethodSelections);
            Assert.Contains("AddedTests.NewTest", Assert.Single(IndexStore.Read(git.Root, "Debug")!.Recordings).Names);

            // An edit after planning must not publish or execute against the
            // stale snapshot. The writer lease must be released afterwards.
            git.Write("app/A.cs", "public static class A { public static int Get() => 9; }");
            priorBytes = File.ReadAllBytes(file);
            gate.VsTest.Clear();
            var raced = await Execute(git.Root, observer: new EditObserver(() =>
                git.Write("app/A.cs", "public static class A { public static int Get() => 10; }")));
            Assert.Equal(ImpactOutcome.AnalysisFailed, raced.Outcome);
            Assert.Equal(priorBytes, File.ReadAllBytes(file));
            Assert.Empty(gate.VsTest);
            using var lease = IndexReuse.Lease(git.Root, "Debug");
        }
        finally
        {
            if (childCreated)
            {
                var childRoot = (await git.OpenAsync(child)).Root;
                DeleteLocal(childRoot);
                git.Git("worktree", "remove", "--force", child);
            }
            DeleteLocal(git.Root);
        }

        Task<ImpactReport> Execute(string root, ImpactMode mode = ImpactMode.Run, IProgressObserver? observer = null) =>
            new ImpactPipeline(gate, observer).ExecuteAsync(new ImpactRequest(mode,
                new AnalysisRequest(root) { AllowChanges = mode == ImpactMode.Run }) { UseRecordedIndex = true }, default);

        static void AssertPassed(ImpactReport report)
        {
            Assert.True(report.Outcome == ImpactOutcome.Passed,
                report.Error + "\n" + string.Join("\n", report.Analysis?.Warnings.Select(w => w.Message) ?? []));
            Assert.Contains(report.Analysis!.Warnings, w => w.Code == "differential-index-synchronized");
        }

        static string[] Consumers(DependencyIndex index, string path)
        {
            var p = Assert.Single(index.Recordings);
            return p.Dependencies[path].Ids(p.TestCount).Select(id => p.Names[id]).ToArray();
        }
        static void DeleteLocal(string root)
        {
            var path = IndexStore.Location(root, "Debug");
            foreach (var name in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*")) File.Delete(name);
        }
    }

    [Fact]
    public void Partial_merge_preserves_shared_consumers_and_never_discards_previous_edges()
    {
        var names = new[] { "T.A", "T.B", "T.C" };
        var previous = new RecordedProject("T.csproj", names, [1, 1, 1],
            new(RepoPath.Comparer) { ["old.cs"] = PostingSet.Encode(3, [0, 1]), ["independent.cs"] = PostingSet.Encode(3, [2]) },
            PostingSet.Encode(3, []), PostingSet.Encode(3, []), scopes: new()
            { ["@fixture"] = new(["old.cs"], false, false, PostingSet.Encode(3, [0, 1])) });
        var fresh = new RecordedProject("T.csproj", ["T.A"], [1],
            new(RepoPath.Comparer) { ["new.cs"] = PostingSet.Every(1) },
            PostingSet.Encode(1, []), PostingSet.Encode(1, []), scopes: new()
            { ["@fixture"] = new(["new.cs"], false, false, PostingSet.Every(1)) });
        var merged = DifferentialMerger.Merge(previous, fresh, whole: false);
        Assert.Equal([0, 1], merged.Dependencies["old.cs"].Ids(3));
        Assert.Equal([0, 1], merged.Dependencies["new.cs"].Ids(3));
        Assert.Equal([2], merged.Dependencies["independent.cs"].Ids(3));
        Assert.Equal(names, merged.Names);
        Assert.Equal([0, 1], merged.Scopes["@fixture"].Consumers.Ids(3));

        var skipped = new RecordedProject("T.csproj", ["T.A"], [1], fresh.Dependencies,
            PostingSet.Every(1), PostingSet.Encode(1, []), skippedCounts: [1]);
        Assert.Throws<InvalidDataException>(() => DifferentialMerger.Merge(previous, skipped, whole: false));
        var whole = DifferentialMerger.Merge(previous, fresh, whole: true);
        Assert.Equal(["T.A"], whole.Names);
        Assert.DoesNotContain("old.cs", whole.Dependencies.Keys);
    }

    [Fact]
    public void New_partial_scope_is_widened_and_generation_round_trips()
    {
        using var folder = new TempFolder();
        var old = RecordedProject.FromNames("T.csproj", new() { ["T.A"] = 1, ["T.B"] = 1 }, new(), []);
        var fresh = new RecordedProject("T.csproj", ["T.A"], [1],
            new(RepoPath.Comparer) { ["new.cs"] = PostingSet.Every(1) }, PostingSet.Encode(1, []), PostingSet.Encode(1, []),
            scopes: new() { ["@new"] = new(["new.cs"], true, false, PostingSet.Every(1)) });
        var merged = DifferentialMerger.Merge(old, fresh, false);
        Assert.Equal(2, merged.Dependencies["new.cs"].Count);
        Assert.Equal(2, merged.UncertainCount);
        var commit = new string('a', 40);
        var generation = IndexGeneration.Create(commit, new IndexEnvironment(folder.Path, new string('b', 64)),
            [new("new.cs", ChangeKind.Modified, new string('c', 64))]);
        var index = new DependencyIndex(IndexStore.Version, folder.Path, commit, "Debug", ["T.csproj"], [merged])
        { Generation = generation };
        var file = Path.Combine(folder.Path, "generation.gmi");
        CompactIndexCodec.Write(file, index);
        var actual = CompactIndexCodec.Read(file);
        Assert.Equal(generation.Id, actual.Generation!.Id);
        Assert.Equal(generation.Inputs, actual.Generation.Inputs);
        Assert.Equal(2, Assert.Single(actual.Recordings).Scopes["@new"].Consumers.Count);
    }

    private sealed class CountingGate : IProcessGate
    {
        private readonly ProcessGate _inner = new();
        internal List<ProcessRequest> VsTest { get; } = [];
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken token)
        {
            if (request.Program == "dotnet" && request.Arguments.FirstOrDefault() == "vstest") VsTest.Add(request);
            return _inner.RunAsync(request, token);
        }
    }

    private sealed class EditObserver(Action edit) : IProgressObserver
    {
        public void AnalysisStarted() { }
        public void ProjectStarted(string path, int number, int count) => edit();
        public void ProjectEnded(ProjectRun run) { }
    }
}
