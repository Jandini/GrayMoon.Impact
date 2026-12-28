using System.Text.Json;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Cli.Tests;

/// <summary>Starts the real program, from a change in a repository to the exit code of the process.</summary>
public sealed class InstalledCommandTests : IDisposable
{
    private readonly AnalysisFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_change_that_breaks_a_test_gives_exit_code_1_and_one_json_document()
    {
        _fixture.Git.Write("app/App.cs", "public static class App { public static int Sum => 0; }");

        var result = await new ProcessGate().RunAsync(
            new ProcessRequest("dotnet", [typeof(CliApplication).Assembly.Location, "run", "--format", "json"], _fixture.Git.Root),
            default);

        Assert.Equal(1, result.ExitCode);
        var document = JsonDocument.Parse(result.Output).RootElement;
        Assert.Equal("app.tests/app.tests.csproj", Assert.Single(document.GetProperty("projects").EnumerateArray()).GetString());
        Assert.Equal("T.Holds", document.GetProperty("execution").GetProperty("projects")[0].GetProperty("failedTests")[0].GetProperty("name").GetString());
        Assert.Contains("Testing 1 of 1", result.Error);
    }
}
