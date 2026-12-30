using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class DependencyProvenanceTests
{
    [Fact]
    public void Separates_direct_module_and_directory_causes_without_counting_duplicates()
    {
        using var writer = new StringWriter();
        var sites = new RecordingWeaver.Site[]
        {
            new(["app/Service.cs"], null, Caller: "Service.Call", Mapping: "direct"),
            new(["app/Service.cs", "app/Other.cs"], null, Caller: "Generated.Helper", Mapping: "module"),
            new(["app/Other.cs"], null, Caller: "Other.Call", Mapping: "direct"),
        };
        var hits = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal)
        {
            ["case-a"] = [0, 2], ["case-b"] = [1], ["@fixture"] = [0],
        };
        var paths = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["case-a"] = ["app/Service.cs"], ["case-b"] = ["app/"], ["case-c"] = ["app/Other.cs"],
        };
        var trace = new DependencyProvenance(writer, "app/Service.cs", sites, hits, paths, [], 3);
        trace.Observe("N.A", ["case-a", "@fixture"]);
        trace.Observe("N.B", ["case-b", "@fixture"]);
        trace.Observe("N.C", ["case-c"]);
        trace.Write();
        var text = writer.ToString();
        Assert.Contains("summary\t2\tall\t\tapp/Service.cs", text);
        Assert.Contains("mapping-summary\t0\tall\tmodule-only", text);
        Assert.Contains("mapping-summary\t2\tall\tdirect", text);
        Assert.Contains("mapping-summary\t1\tall\tmodule", text);
        Assert.Contains("managed\t2\tlocal/group\tdirect\tService.Call", text);
        Assert.Contains("managed\t1\tlocal/group\tmodule\tGenerated.Helper", text);
        Assert.Contains("resource\t1\tlocal/group\texact\tapp/Service.cs", text);
        Assert.Contains("resource\t1\tlocal/group\tdirectory\tapp/", text);
        Assert.DoesNotContain("Other.Call", text);
    }

    [Fact]
    public void Shared_reason_expands_to_all_methods_without_double_counting()
    {
        using var writer = new StringWriter();
        var sites = new RecordingWeaver.Site[]
        {
            new(["app/Service.cs"], null, Caller: "Shared.Call", Mapping: "direct"),
        };
        var hits = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal)
        {
            ["*"] = [0], ["case-a"] = [0],
        };
        var trace = new DependencyProvenance(writer, "app/Service.cs", sites, hits,
            new(StringComparer.Ordinal), ["*"], 2);
        trace.Observe("N.A", ["case-a"]);
        trace.Observe("N.B", ["case-b"]);
        trace.Write();
        Assert.Contains("summary\t2\tall", writer.ToString());
        Assert.Contains("managed\t2\tshared\tdirect\tShared.Call", writer.ToString());
    }
}
