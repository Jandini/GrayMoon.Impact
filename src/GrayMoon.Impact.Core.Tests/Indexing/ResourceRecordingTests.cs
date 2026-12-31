using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class ResourceRecordingTests
{
    [Fact]
    public void Filtered_directory_postings_are_recursive_case_insensitive_and_survive_roundtrip()
    {
        using var folder = new TempFolder();
        var recorded = RecordedProject.FromNames("T.csproj",
            new() { ["T.Scan"] = 1, ["T.Read"] = 1, ["T.Uncertain"] = 1 },
            new() { [ResourceDependency.Search("assets", ".cs")] = ["T.Scan"],
                ["assets/layout.js"] = ["T.Read"] }, ["T.Uncertain"]);
        var index = new DependencyIndex(IndexStore.Version, folder.Path, new string('a', 40), "Debug",
            [recorded.Project], [recorded]);
        var path = Path.Combine(folder.Path, "index.gmi");
        CompactIndexCodec.Write(path, index);
        var loaded = CompactIndexCodec.Read(path);
        var project = Assert.Single(loaded.Recordings);
        Assert.Single(project.Lookup("assets/sub/Code.CS"));
        Assert.Empty(project.Lookup("other/Code.cs"));
        Assert.Single(project.Lookup("assets/layout.js"));
        Assert.Empty(project.Lookup("assets/sub/other.js"));
        Assert.True(ResourceDependency.Matches(ResourceDependency.Search(".", ".js"), "assets/layout.js"));
        var change = new ChangeSet(new("base", "base", true, false), [new("assets/layout.js", ChangeKind.Modified)], []);
        var result = IndexedPlanner.Select(loaded, change)!;
        Assert.Equal(["T.Read", "T.Uncertain"], Assert.Single(result.Plan.MethodSelections).Value.Methods.Keys.Order());
    }

    [Fact]
    public async Task Woven_resource_reads_and_scratch_operations_select_only_real_consumers()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        git.Write("assets/layout.js", "one");
        git.Write("assets/Probe.cs", "// source");
        git.Write("assets/sub/style.css", "body {}");
        git.Write("tests/Tests.csproj", Library(XunitOnVsTest));
        git.Write("tests/Tests.cs", """
            using System;
            using System.IO;
            using System.Linq;
            using Xunit;
            public class ResourceTests
            {
                private static string Assets() => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../assets"));
                [Fact] public void JavaScript()
                {
                    using var reader = new StreamReader(Path.Combine(Assets(), "layout.js"));
                    Assert.Equal("one", reader.ReadToEnd());
                }
                [Fact] public void FileHandle()
                {
                    using var stream = new FileStream(Path.Combine(Assets(), "layout.js"), FileMode.Open, FileAccess.Read);
                    Assert.Equal((int)'o', stream.ReadByte());
                }
                [Fact] public void Scan()
                {
                    Assert.Single(Directory.EnumerateFiles(Assets(), "*.cs", SearchOption.AllDirectories));
                    Assert.Single(Directory.GetDirectories(Assets(), "*"));
                }
                [Fact] public void Scratch()
                {
                    var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(temp);
                    try
                    {
                        var source = Path.Combine(temp, "a.txt");
                        var copy = Path.Combine(temp, "b.txt");
                        var moved = Path.Combine(temp, "c.txt");
                        File.WriteAllText(source, "scratch");
                        File.Copy(source, copy);
                        File.Move(copy, moved);
                        using (var reader = new StreamReader(moved))
                            Assert.Equal("scratch", reader.ReadToEnd());
                        File.Delete(moved);
                    }
                    finally { Directory.Delete(temp, true); }
                }
                [Fact] public void CopyResource()
                {
                    var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
                    try
                    {
                        File.Copy(Path.Combine(Assets(), "layout.js"), temp);
                        Assert.Equal("one", File.ReadAllText(temp));
                    }
                    finally { File.Delete(temp); }
                }
                [Fact] public void Stylesheet()
                {
                    using var stream = File.OpenRead(Path.Combine(Assets(), "sub", "style.css"));
                    Assert.Equal((int)'b', stream.ReadByte());
                }
            }
            """);
        git.Commit();
        var gate = new ProcessGate();
        try
        {
            var baseline = await new IndexBuilder(gate).BuildAsync(git.Root, "Debug", null, default);
            Assert.Equal(6, baseline.Tests);
            var index = IndexStore.Read(git.Root, "Debug")!;
            var project = Assert.Single(index.Recordings);
            Assert.Equal(0, project.ResourceUncertainCount);
            Assert.Equal(0, project.UncertainCount);
            Assert.Equal(["ResourceTests.Scan"], project.Lookup("assets/Probe.cs").SelectMany(p => p.Ids(project.TestCount)).Distinct().Select(id => project.Names[id]).Order());
            Assert.Equal(["ResourceTests.CopyResource", "ResourceTests.FileHandle", "ResourceTests.JavaScript"],
                project.Lookup("assets/layout.js").SelectMany(p => p.Ids(project.TestCount)).Distinct().Select(id => project.Names[id]).Order());
            Assert.Equal(["ResourceTests.Stylesheet"], project.Lookup("assets/sub/style.css").SelectMany(p => p.Ids(project.TestCount)).Distinct().Select(id => project.Names[id]).Order());

            git.Write("assets/layout.js", "two");
            var report = await new ImpactPipeline(gate).ExecuteAsync(new ImpactRequest(ImpactMode.Run,
                new AnalysisRequest(git.Root) { AllowChanges = true }) { UseRecordedIndex = true }, default);
            Assert.Equal(ImpactOutcome.TestsFailed, report.Outcome);
            Assert.Equal(3, Assert.Single(report.Runs!).Counts!.Failed);
            Assert.Equal(3, Assert.Single(report.Analysis!.Plan.MethodSelections).Value.Methods.Count);
            Assert.Equal(index.Generation!.Id, IndexStore.Read(git.Root, "Debug")!.Generation!.Id);
        }
        finally
        {
            var path = IndexStore.Location(git.Root, "Debug");
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
