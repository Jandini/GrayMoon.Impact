using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Processes;

/// <summary>
/// On a busy computer a program can start its own children before the gate continues. A child must be a part of the
/// process tree from its first moment, or a stop does not reach it.
/// </summary>
public sealed class ProcessGateSlowStartTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task A_time_limit_stops_children_that_started_before_the_gate_continued()
    {
        var gate = new ProcessGate(ProcessGate.MaxOutputCharacters, started: () => Thread.Sleep(1000));
        var request = new ProcessRequest("git", ["-c", "alias.x=!sh -c 'sleep 4; echo late > marker'; true", "x"], _folder.Path)
        {
            Timeout = TimeSpan.FromMilliseconds(500),
        };

        var result = await gate.RunAsync(request, default);
        await Task.Delay(TimeSpan.FromSeconds(5));

        Assert.True(result.TimedOut);
        Assert.False(File.Exists(Path.Combine(_folder.Path, "marker")));
    }
}
