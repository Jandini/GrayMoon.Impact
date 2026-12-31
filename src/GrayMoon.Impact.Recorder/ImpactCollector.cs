using Microsoft.VisualStudio.TestPlatform.ObjectModel.DataCollection;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.DataCollector.InProcDataCollector;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.InProcDataCollector;

namespace GrayMoon.Impact.Recorder;

public sealed class ImpactCollector : InProcDataCollection
{
    private RecordingProgressWriter? _progress;
#if IMPACT_BENCHMARK_METRICS
    private BenchmarkMetrics? _metrics;
    private CaseAllocationDiagnostics? _caseAllocations;
#endif

    public void Initialize(IDataCollectionSink dataCollectionSink) { }
    public void TestSessionStart(TestSessionStartArgs testSessionStartArgs)
    {
#if IMPACT_BENCHMARK_METRICS
        _metrics = BenchmarkMetrics.Start();
        _caseAllocations = CaseAllocationDiagnostics.Start();
#endif
        var path = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_RECORDING_PROGRESS");
        if (!string.IsNullOrEmpty(path))
        {
            _progress = new RecordingProgressWriter(path);
            _progress.StartSession();
        }
    }

    public void TestCaseStart(TestCaseStartArgs testCaseStartArgs)
    {
        if (testCaseStartArgs.TestCase is { } test)
            Probe.Start(test.Id, test.FullyQualifiedName);
        else Probe.Start(Guid.Empty, "");
        _progress?.StartCase(testCaseStartArgs.TestCase?.FullyQualifiedName ?? "");
#if IMPACT_BENCHMARK_METRICS
        _caseAllocations?.Begin(testCaseStartArgs.TestCase?.Id ?? Guid.Empty, testCaseStartArgs.TestCase?.FullyQualifiedName ?? "");
#endif
    }

    public void TestCaseEnd(TestCaseEndArgs testCaseEndArgs)
    {
#if IMPACT_BENCHMARK_METRICS
        _caseAllocations?.End(testCaseEndArgs.DataCollectionContext.TestCase?.Id ?? Guid.Empty);
#endif
        Probe.End(testCaseEndArgs.DataCollectionContext.TestCase?.Id ?? Guid.Empty);
        _progress?.EndCase();
    }

    public void TestSessionEnd(TestSessionEndArgs testSessionEndArgs)
    {
        _progress?.EndSession();
        var path = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_RECORDING");
        if (!string.IsNullOrEmpty(path)) Probe.Complete(path);
#if IMPACT_BENCHMARK_METRICS
        _caseAllocations?.Finish();
        _metrics?.Finish();
#endif
    }
}
