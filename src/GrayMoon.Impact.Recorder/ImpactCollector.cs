using Microsoft.VisualStudio.TestPlatform.ObjectModel.DataCollection;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.DataCollector.InProcDataCollector;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.InProcDataCollector;

namespace GrayMoon.Impact.Recorder;

public sealed class ImpactCollector : InProcDataCollection
{
    public void Initialize(IDataCollectionSink dataCollectionSink) { }
    public void TestSessionStart(TestSessionStartArgs testSessionStartArgs) { }

    public void TestCaseStart(TestCaseStartArgs testCaseStartArgs)
    {
        if (testCaseStartArgs.TestCase is { } test)
            Probe.Start(test.Id, test.FullyQualifiedName.Split('(', 2)[0]);
        else Probe.Start(Guid.Empty, "");
    }

    public void TestCaseEnd(TestCaseEndArgs testCaseEndArgs) =>
        Probe.End(testCaseEndArgs.DataCollectionContext.TestCase?.Id ?? Guid.Empty);

    public void TestSessionEnd(TestSessionEndArgs testSessionEndArgs)
    {
        var path = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_RECORDING");
        if (!string.IsNullOrEmpty(path)) Probe.Complete(path);
    }
}
