using System.Text.Json;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Cli.Tests;

public sealed class DoctorTests : IDisposable
{
    private readonly GitFixture _git = new();

    public void Dispose() => _git.Dispose();

    private async Task<(int ExitCode, string[] Checks)> ExamineAsync(string? folder = null, string path = "")
    {
        var cli = new CliFixture(folder ?? _git.Root) { Variables = { ["PATH"] = path } };
        var (exitCode, output, _) = await cli.RunAsync(["doctor", "--format", "json"]);
        var document = JsonDocument.Parse(output).RootElement;
        Assert.Equal(exitCode, document.GetProperty("exitCode").GetInt32());
        return (exitCode, [.. document.GetProperty("checks").EnumerateArray().Select(check => $"{check.GetProperty("name")} {check.GetProperty("status")}")]);
    }

    private string[] Files() =>
        [.. Directory.GetFiles(_git.Root, "*", SearchOption.AllDirectories).Order().Select(file => $"{file} {File.GetLastWriteTimeUtc(file):O}")];

    [Fact]
    public async Task Examines_each_prerequisite_and_changes_nothing()
    {
        _git.Write("t/T.csproj", Library(XunitOnVsTest));
        _git.Commit();
        var before = Files();

        var (exitCode, checks) = await ExamineAsync();

        Assert.Equal(0, exitCode);
        // The project has no restore, which is a warning.
        Assert.Equal(["git ok", "repository ok", "dotnet ok", "runner ok", "projects ok", "projects warning", "provider note"], checks);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Finds_the_projects_of_a_solution_in_a_linked_folder()
    {
        _git.Write("t/T.csproj", Library(XunitOnVsTest));
        _git.Write("All.slnx", """<Solution><Project Path="t/T.csproj" /></Solution>""");
        var link = Path.Combine(_git.Outside, "link");
        TempFolder.Link(link, _git.Root);

        try
        {
            var (exitCode, output, _) = await new CliFixture(link).RunAsync(["doctor", "--solution", Path.Combine(link, "All.slnx")]);

            Assert.Equal(0, exitCode);
            Assert.Contains("1 projects with 1 test projects.", output);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Warns_about_a_test_project_that_the_tool_cannot_start()
    {
        _git.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        _git.Write("t/T.csproj", Library(XunitOnVsTest));

        var (exitCode, output, _) = await new CliFixture(_git.Root).RunAsync(["doctor", "--quiet"]);

        Assert.Equal(0, exitCode);
        Assert.Contains("t/T.csproj: The project uses Microsoft.Testing.Platform", output);
    }

    [Fact]
    public async Task A_missing_repository_and_a_missing_sdk_give_exit_code_3()
    {
        var outside = await ExamineAsync(_git.Outside);
        var missing = await ExamineAsync(Path.Combine(_git.Outside, "missing"));
        _git.Write("global.json", """{ "sdk": { "version": "99.0.100" } }""");
        var sdk = await ExamineAsync();

        Assert.Equal((3, 3, 3), (outside.ExitCode, missing.ExitCode, sdk.ExitCode));
        Assert.Contains("repository failed", outside.Checks);
        Assert.Contains("dotnet ok", outside.Checks);
        Assert.Contains("repository failed", missing.Checks);
        Assert.Equal(["git ok", "repository ok", "dotnet failed", "provider note"], sdk.Checks);
    }

    [Fact]
    public async Task A_damaged_project_gives_exit_code_5()
    {
        _git.Write("t/T.csproj", "<Project");

        var (exitCode, checks) = await ExamineAsync();

        Assert.Equal(5, exitCode);
        Assert.Contains("projects failed", checks);
    }
}
