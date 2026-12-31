#if IMPACT_BENCHMARK_METRICS
using System.Diagnostics;
using System.Text;

namespace GrayMoon.Impact.Recorder;

// Diagnostic-only, process-wide approximate allocation deltas between serial
// collector events. Background work is included, deferred rows may be grouped.
internal sealed class CaseAllocationDiagnostics(string path)
{
    private readonly List<string> _rows = [];
    private Guid _id;
    private string _name = "";
    private long _allocated;
    private long _start;
    private bool _invalid;

    internal static CaseAllocationDiagnostics? Start() =>
        Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_CASE_ALLOCATIONS") is { Length: > 0 } path
            ? new(path) : null;

    internal void Begin(Guid id, string name)
    {
        if (_id != Guid.Empty || id == Guid.Empty) _invalid = true;
        _id = id;
        _name = name;
        _allocated = GC.GetTotalAllocatedBytes(precise: false);
        _start = Stopwatch.GetTimestamp();
    }

    internal void End(Guid id)
    {
        if (_id == Guid.Empty || _id != id) { _invalid = true; return; }
        var bytes = Math.Max(0, GC.GetTotalAllocatedBytes(precise: false) - _allocated);
        var seconds = Stopwatch.GetElapsedTime(_start).TotalSeconds;
        _rows.Add(FormattableString.Invariant($"{id:D}\t{Convert.ToBase64String(Encoding.UTF8.GetBytes(_name))}\t{bytes}\t{seconds:R}"));
        _id = Guid.Empty;
    }

    internal void Finish()
    {
        if (_invalid || _id != Guid.Empty) throw new InvalidDataException("Invalid serial case allocation lifecycle.");
        File.WriteAllLines(path, _rows);
    }
}
#endif
