using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class RecordingResumeTests
{
    [Fact]
    public async Task Timed_out_project_preserves_published_index_and_resume_skips_completed_project()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        foreach (var name in new[] { "Alpha", "Beta" })
        {
            git.Write($"{name}/{name}.csproj", Library(XunitOnVsTest));
            git.Write($"{name}/Tests.cs", OneTest);
        }
        var commit = git.Commit();
        var path = IndexStore.Location(git.Root, "Debug");
        var previous = new DependencyIndex(IndexStore.Version, git.Root, commit, "Debug",
            ["previous/Tests.csproj"], [RecordedProject.FromNames("previous/Tests.csproj",
                new() { ["Demo.Tests.Passes"] = 1 }, new(), [])]);
        IndexStore.Write(previous);
        var oldBytes = File.ReadAllBytes(path);
        try
        {
            var gate = new RecordingGate(failSecond: true);
            var logs = new List<string>();
            var timeout = TimeSpan.FromMinutes(10);
            await Assert.ThrowsAsync<ImpactException>(() => new IndexBuilder(gate).BuildAsync(git.Root, "Debug",
                logs.Add, default, options: new() { Timeout = timeout }));
            Assert.Equal(2, gate.Executions.Count);
            Assert.All(gate.Executions, execution => Assert.Equal(timeout, execution.Timeout));
            Assert.Contains(logs, message => message.Contains("timed out", StringComparison.Ordinal));
            Assert.Equal(oldBytes, File.ReadAllBytes(path));

            var retry = new RecordingGate(failSecond: false);
            var events = new List<IndexRecordingProgress>();
            var result = await new IndexBuilder(retry).BuildAsync(git.Root, "Debug", null, default, events.Add,
                new() { Resume = true, Timeout = timeout });
            Assert.Equal(2, result.Recorded);
            Assert.Single(retry.Executions);
            Assert.Contains(events, e => e.Phase == IndexRecordingPhase.ProjectResumed);
            Assert.Equal(2, IndexStore.Read(git.Root, "Debug")!.Recordings.Length);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
                File.Delete(file);
        }
    }

    private sealed class RecordingGate(bool failSecond) : IProcessGate
    {
        private readonly ProcessGate _inner = new();
        internal List<ProcessRequest> Executions { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken token)
        {
            if (request.Program == "dotnet" && request.Arguments.Count > 0 && request.Arguments[0] == "vstest")
            {
                Executions.Add(request);
                if (failSecond && Executions.Count == 2)
                    return Task.FromResult(new ProcessResult(-1, "", "", true, true));
            }
            return _inner.RunAsync(request, token);
        }
    }
}
