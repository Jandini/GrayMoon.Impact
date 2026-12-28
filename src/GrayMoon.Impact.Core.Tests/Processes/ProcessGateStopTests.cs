using System.Diagnostics;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Processes;

/// <summary>In its own class, so that its waits run at the same time as other tests.</summary>
public sealed class ProcessGateTimeLimitTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ProcessGate _gate = new();

    public void Dispose() => _folder.Dispose();

    private ProcessRequest Shell(string script) =>
        new("git", ["-c", $"alias.x=!{script}", "x"], _folder.Path);

    [Fact]
    public async Task A_time_limit_stops_the_whole_process_tree()
    {
        var marker = Path.Combine(_folder.Path, "marker");
        // The inner shell writes the marker later. It must be gone before that.
        var request = Shell("sh -c 'sleep 4; echo late > marker'; true") with { Timeout = TimeSpan.FromSeconds(1) };

        var result = await _gate.RunAsync(request, default);
        await Task.Delay(TimeSpan.FromSeconds(5));

        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
        Assert.False(File.Exists(marker));
    }
}

/// <summary>In its own class, so that its waits run at the same time as other tests.</summary>
public sealed class ProcessGateCancellationTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ProcessGate _gate = new();

    public void Dispose() => _folder.Dispose();

    private ProcessRequest Shell(string script) =>
        new("git", ["-c", $"alias.x=!{script}", "x"], _folder.Path);

    [Fact]
    public async Task A_cancellation_stops_the_whole_process_tree()
    {
        var marker = Path.Combine(_folder.Path, "marker");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _gate.RunAsync(Shell("sh -c 'sleep 4; echo late > marker'; true"), cancel.Token));
        await Task.Delay(TimeSpan.FromSeconds(5));

        Assert.False(File.Exists(marker));
    }
}

/// <summary>In its own class, so that its waits run at the same time as other tests.</summary>
public sealed class ProcessGatePipeTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ProcessGate _gate = new();

    public void Dispose() => _folder.Dispose();

    private ProcessRequest Shell(string script) =>
        new("git", ["-c", $"alias.x=!{script}", "x"], _folder.Path);

    [Fact]
    public async Task Does_not_wait_for_a_grandchild_that_holds_the_pipe()
    {
        var clock = Stopwatch.StartNew();

        var result = await _gate.RunAsync(Shell("echo done; sleep 20 & exit 0"), default);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("done", result.Output);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
    }
}
