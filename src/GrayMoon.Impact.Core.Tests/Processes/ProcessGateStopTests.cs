using System.Diagnostics;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Processes;

/// <summary>
/// A stop must reach each program of the process tree, also a program that started before the gate continued. This occurs
/// on a busy computer. Here the gate always continues only when the inner program runs.
/// </summary>
public sealed class ProcessGateStopTests : IDisposable
{
    // The inner shell writes a sign of life ten times each second, but it ends by itself if the stop does not reach it.
    private const string Script = "sh -c 'for i in $(seq 200); do echo alive >> life; sleep 0.1; done'; true";

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Life => Path.Combine(_folder.Path, "life");

    private ProcessRequest Request => new("git", ["-c", $"alias.x=!{Script}", "x"], _folder.Path);

    private void WaitForLife() =>
        Assert.True(SpinWait.SpinUntil(() => File.Exists(Life), TimeSpan.FromSeconds(15)), "The inner program did not start.");

    private async Task AssertNoLifeAsync()
    {
        var length = new FileInfo(Life).Length;
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(length, new FileInfo(Life).Length);
    }

    [Fact]
    public async Task A_time_limit_stops_the_whole_process_tree()
    {
        var gate = new ProcessGate(ProcessGate.MaxOutputCharacters, WaitForLife);

        var result = await gate.RunAsync(Request with { Timeout = TimeSpan.FromMilliseconds(300) }, default);

        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
        await AssertNoLifeAsync();
    }

    [Fact]
    public async Task A_cancellation_stops_the_whole_process_tree()
    {
        using var cancel = new CancellationTokenSource();
        var gate = new ProcessGate(ProcessGate.MaxOutputCharacters, () =>
        {
            WaitForLife();
            cancel.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.RunAsync(Request, cancel.Token));

        await AssertNoLifeAsync();
    }

    [Fact]
    public async Task Programs_that_run_at_the_same_time_use_no_threads_of_the_pool()
    {
        const int count = 16;
        using var cancel = new CancellationTokenSource();
        var gate = new ProcessGate();
        var runs = Enumerable.Range(0, count)
            .Select(_ => gate.RunAsync(new ProcessRequest("git", ["-c", "alias.x=!sleep 20", "x"], _folder.Path), cancel.Token))
            .ToList();

        // With two blocked threads for each program, the pool has no free thread and a queue.
        var clock = Stopwatch.StartNew();
        await Task.Run(() => { });
        var wait = clock.Elapsed;
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(runs));

        Assert.InRange(wait, TimeSpan.Zero, TimeSpan.FromMilliseconds(400));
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
