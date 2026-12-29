using System.Text.Json;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Cli.Tests;

/// <summary>From the command line to the tests, with a real provider index and real projects.</summary>
public sealed class ClassLevelTests : ProviderFixture
{
    private async Task<JsonElement> RunAsync(string line)
    {
        var cli = new CliFixture(Git.Root) { Variables = { ["PATH"] = ProviderFactAttribute.SearchPath! } };
        var (_, output, _) = await cli.RunAsync([.. line.Split(' '), "--level", "class", "--format", "json"]);
        return JsonDocument.Parse(output).RootElement;
    }

    [ProviderFact]
    public async Task Runs_only_the_classes_that_use_the_change()
    {
        Git.Write(".gitignore", "obj/\nbin/\n.codegraph/\n");
        Git.Write("core/core.csproj", Library());
        WriteCode("core/One.cs", "namespace N; public class One { public int V() => 1; }");
        WriteCode("core/Two.cs", "namespace N; public class Two { public int V() => 2; }");
        Git.Write("core.tests/core.tests.csproj", Library(XunitOnVsTest + Reference("../core/core.csproj")));
        foreach (var name in new[] { "One", "Two" })
            WriteCode($"core.tests/{name}Tests.cs", $"namespace N; public class {name}Tests {{ [Xunit.Fact] public void T() {{ Xunit.Assert.InRange(new {name}().V(), 1, 2); }} }}");
        Git.Commit();
        CreateIndex();
        WriteCode("core/One.cs", "namespace N; public class One { public int V() => 5; }");

        var analyze = await RunAsync("analyze");
        var plan = await RunAsync("run --dry-run");
        var run = await RunAsync("run");

        static string? Reason(JsonElement document) => document.GetProperty("classLevel").GetProperty("projects")[0].GetProperty("reason").GetString();
        Assert.Equal("index-not-usable", Reason(analyze));
        Assert.Null(Reason(plan));
        Assert.True(plan.GetProperty("classLevel").GetProperty("indexUpdated").GetBoolean());
        Assert.False(run.GetProperty("classLevel").GetProperty("indexUpdated").GetBoolean());
        Assert.Equal(1, run.GetProperty("exitCode").GetInt32());
        Assert.Equal(1, run.GetProperty("execution").GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal("N.OneTests", run.GetProperty("execution").GetProperty("projects")[0].GetProperty("failedTests")[0].GetProperty("className").GetString());
    }
}
