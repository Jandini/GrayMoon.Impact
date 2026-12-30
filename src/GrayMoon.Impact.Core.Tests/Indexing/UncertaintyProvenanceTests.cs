namespace GrayMoon.Impact.Core.Tests.Indexing;

using GrayMoon.Impact.Core.Indexing;

public sealed class UncertaintyProvenanceTests
{
    [Fact]
    public void Reports_exact_operation_and_scope_expansion()
    {
        using var output = new StringWriter();
        var sites = new RecordingWeaver.Site[]
        {
            new(["app/Service.cs"], null, Caller: "Service.Run", Operation: "Process.Start", Mapping: "direct"),
            new(["app/Service.cs"], null, Caller: "Fixture.Read", Operation: "File.Open", Mapping: "direct"),
            new(["app/Service.cs"], null, Caller: "Generated.Helper", Mapping: "module"),
        };
        var trace = new UncertaintyProvenance(output, sites,
            new(StringComparer.Ordinal) { ["*"] = [0] },
            new(StringComparer.Ordinal) { ["@fixture"] = [1] },
            new(StringComparer.Ordinal) { ["@fixture"] = [2] },
            new(StringComparer.Ordinal) { "*" }, 3);
        trace.Observe("N.T.A", ["@fixture"], false);
        trace.Observe("N.T.B", ["@fixture"], false);
        trace.Observe("N.T.C", [], true);
        trace.Write();
        var rows = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(rows, row => row.StartsWith("managed\t3\tproject-wide\t*\tService.Run\tProcess.Start", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("resource\t2\tgroup\t@fixture\tFixture.Read\tFile.Open", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("module-fallback\t2\tgroup\t@fixture", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("identity\t1\tmethod", StringComparison.Ordinal));
    }
}
