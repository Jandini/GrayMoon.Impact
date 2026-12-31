#if IMPACT_BENCHMARK_METRICS
using System.Diagnostics;
using System.Globalization;

namespace GrayMoon.Impact.Recorder;

/// <summary>Only compiled into development benchmark recorder binaries.
/// Session boundary snapshots, no per-hit telemetry or production protocol changes.</summary>
internal sealed class BenchmarkMetrics(string path)
{
    private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: true);
    private readonly int[] _collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly TimeSpan _cpu = Cpu();
    private static TimeSpan Cpu()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    internal static BenchmarkMetrics? Start() =>
        Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_BENCHMARK_METRICS") is { Length: > 0 } path
            ? new(path) : null;

    internal void Finish()
    {
        using var process = Process.GetCurrentProcess();
        var cpu = (process.TotalProcessorTime - _cpu).TotalSeconds;
        var elapsed = Stopwatch.GetElapsedTime(_started).TotalSeconds;
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - _allocated;
        var gen0 = GC.CollectionCount(0) - _collections[0];
        var gen1 = GC.CollectionCount(1) - _collections[1];
        var gen2 = GC.CollectionCount(2) - _collections[2];
        File.WriteAllText(path, FormattableString.Invariant(
            $"{{\"serverGC\":{(System.Runtime.GCSettings.IsServerGC ? "true" : "false")},\"testhostCpuSeconds\":{cpu},\"sessionSeconds\":{elapsed},\"managedAllocatedBytes\":{allocated},\"gen0\":{gen0},\"gen1\":{gen1},\"gen2\":{gen2},\"peakWorkingSetBytes\":{process.PeakWorkingSet64}}}"));
    }
}
#endif
