using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class ParallelRecordingTests
{
    [Fact]
    public async Task Shared_library_is_prepared_serially_then_two_private_testhosts_overlap()
    {
        using var git = new GitFixture();
        git.Write(".gitignore", "**/bin/\n**/obj/\n");
        git.Write("Shared/Shared.csproj", Library());
        git.Write("Shared/Number.cs", "public static class Number { public static int Get() => 42; }");
        foreach (var name in new[] { "Alpha", "Beta" })
        {
            git.Write($"{name}/{name}.csproj", Library(XunitOnVsTest + Reference("../Shared/Shared.csproj")));
            git.Write($"{name}/Tests.cs", $"namespace {name}; public class Tests {{ [Xunit.Fact] public void Passes() => Xunit.Assert.Equal(42, Number.Get()); }}");
        }
        git.Commit();
        var path = IndexStore.Location(git.Root, "Debug");
        try
        {
            var gate = new OverlapGate();
            var result = await new IndexBuilder(gate).BuildAsync(git.Root, "Debug", null, default,
                options: new() { Jobs = 2, Timeout = TimeSpan.FromMinutes(10) });
            Assert.Equal(2, result.Recorded);
            Assert.Equal(2, gate.Peak);
            Assert.Equal(2, gate.Builds);
            Assert.False(gate.BuildOverlap);
            var index = IndexStore.Read(git.Root, "Debug")!;
            Assert.Equal(2, index.Recordings.Length);
            Assert.All(index.Recordings, p => Assert.Equal(1, p.Dependencies["Shared/Number.cs"].Count));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
                File.Delete(file);
        }
    }

    private sealed class OverlapGate : IProcessGate
    {
        private readonly ProcessGate _inner = new();
        private readonly object _gate = new();
        private readonly TaskCompletionSource _bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _active;
        internal int Peak { get; private set; }
        internal int Builds { get; private set; }
        internal bool BuildOverlap { get; private set; }

        public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken token)
        {
            if (request.Program != "dotnet" || request.Arguments.Count == 0)
                return await _inner.RunAsync(request, token);
            if (request.Arguments[0] == "build")
            {
                lock (_gate) { Builds++; BuildOverlap |= _active > 0; }
            }
            if (request.Arguments[0] != "vstest") return await _inner.RunAsync(request, token);
            lock (_gate)
            {
                _active++;
                Peak = Math.Max(Peak, _active);
                BuildOverlap |= Builds != 2;
                if (_active == 2) _bothStarted.TrySetResult();
            }
            try
            {
                await _bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
                return await _inner.RunAsync(request, token);
            }
            finally { lock (_gate) _active--; }
        }
    }
}
