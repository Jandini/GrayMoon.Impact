using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Projects;

/// <summary>Reads real projects with the installed SDK. No test here needs a restore.</summary>
public sealed class ProjectReaderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Task<ProjectGraph> ReadAsync(string? solution = null, string? configuration = null, params string[] projects) =>
        new ProjectReader(new ProcessGate()).ReadAsync(
            new ProjectReadRequest(_folder.Path, projects)
            {
                Solution = solution is null ? null : Path.Combine(_folder.Path, solution),
                Configuration = configuration,
            },
            default);

    [Fact]
    public async Task Reads_items_linked_files_references_and_test_projects()
    {
        _folder.Write("shared/deep/Shared.cs", "");
        _folder.Write("lib/Lib.csproj", Library("""<Compile Include="../shared/**/*.cs" /><None Include="data.txt" />"""));
        _folder.Write("lib/Code.cs", "");
        _folder.Write("lib/data.txt", "");
        _folder.Write("test/Test.csproj", Library(XunitOnVsTest + Reference("../lib/Lib.csproj")));

        var graph = await ReadAsync(projects: ["lib/Lib.csproj", "test/Test.csproj"]);

        var lib = graph.Projects[0];
        Assert.All(new[] { "shared/deep/Shared.cs", "lib/Code.cs", "lib/data.txt" }, path => Assert.Contains(path, lib.Items));
        Assert.False(lib.IsTestProject);
        Assert.Equal(["lib/Lib.csproj"], graph.Projects[1].References);
        Assert.True(graph.Projects[1].IsTestProject);
        Assert.False(graph.Projects[1].UsesMtp);
        Assert.Equal(["lib/Lib.csproj", "test/Test.csproj"], graph.Warnings.Select(warning => warning.Path));
        Assert.All(graph.Warnings, warning => Assert.Equal(WarningCodes.ProjectNotRestored, warning.Code));
    }

    [Fact]
    public async Task Uses_the_items_and_references_of_each_target_framework_and_the_configuration()
    {
        _folder.Write("a/A.csproj", Library());
        _folder.Write("b/B.csproj", Library());
        _folder.Write("extra/Extra.cs", "");
        _folder.Write("m/M.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;netstandard2.0</TargetFrameworks></PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'netstandard2.0'">{Reference("../a/A.csproj")}<Compile Include="../extra/Extra.cs" /></ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Odd;Name'">{Reference("../b/B.csproj")}</ItemGroup>
            </Project>
            """);

        var normal = await ReadAsync(projects: "m/M.csproj");
        var odd = await ReadAsync(configuration: "Odd;Name", projects: "m/M.csproj");

        var project = normal.Projects.Single(project => project.Path == "m/M.csproj");
        Assert.Equal(["a/A.csproj"], project.References);
        Assert.Contains("extra/Extra.cs", project.Items);
        Assert.Equal(["a/A.csproj", "b/B.csproj"], odd.Projects.Single(project => project.Path == "m/M.csproj").References.Order());
    }

    [Theory]
    [InlineData("All.slnx")]
    [InlineData("All.sln")]
    [InlineData("All.slnf")]
    public async Task A_solution_limits_the_scope_but_not_the_referenced_projects(string solution)
    {
        _folder.Write("a/A.csproj", Library(Reference("../b/B.csproj")));
        _folder.Write("b/B.csproj", Library(Reference("../c/C.csproj")));
        _folder.Write("c/C.csproj", Library());
        _folder.Write("d/D.csproj", "<Project");
        _folder.Write("All.slnx", """<Solution><Project Path="a/A.csproj" /></Solution>""");
        _folder.Write("All.slnf", """{ "solution": { "path": "All.slnx", "projects": [ "a\\A.csproj" ] } }""");
        _folder.Write("All.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "A", "a\A.csproj", "{7B1D2F0A-0000-4000-8000-000000000001}"
            EndProject
            Global
            EndGlobal
            """);

        var graph = await ReadAsync(solution, projects: ["a/A.csproj", "b/B.csproj", "c/C.csproj", "d/D.csproj"]);

        Assert.Equal(["a/A.csproj", "b/B.csproj", "c/C.csproj"], graph.Projects.Select(project => project.Path));
        Assert.Equal(["d/D.csproj"], graph.OtherProjectFiles);
    }

    [Fact]
    public async Task A_missing_solution_and_a_damaged_project_have_different_exit_codes()
    {
        _folder.Write("d/D.csproj", "<Project");

        var solution = await Assert.ThrowsAsync<ImpactException>(() => ReadAsync("No.slnx"));
        var project = await Assert.ThrowsAsync<ImpactException>(() => ReadAsync(projects: "d/D.csproj"));

        Assert.Equal(ImpactExitCode.Prerequisite, solution.ExitCode);
        Assert.Equal(ImpactExitCode.Analysis, project.ExitCode);
        Assert.Contains("d/D.csproj", project.Message);
    }

    [Fact]
    public async Task A_missing_sdk_is_a_missing_prerequisite()
    {
        _folder.Write("a/A.csproj", Library());
        _folder.Write("global.json", """{ "sdk": { "version": "99.0.100" } }""");

        var error = await Assert.ThrowsAsync<ImpactException>(() => ReadAsync(projects: "a/A.csproj"));

        Assert.Equal(ImpactExitCode.Prerequisite, error.ExitCode);
        Assert.Contains("99.0.100", error.Message);
    }

    [Fact]
    public async Task Warns_about_references_it_cannot_follow()
    {
        using var other = new TempFolder();
        var outside = other.Write("O.csproj", Library());
        _folder.Write("a/A.csproj", Library(Reference(outside) + Reference("../gone/Gone.csproj")));

        var graph = await ReadAsync(projects: "a/A.csproj");

        Assert.Empty(Assert.Single(graph.Projects).References);
        Assert.Equal(
            [WarningCodes.ProjectNotRestored, WarningCodes.ReferenceNotFound, WarningCodes.ReferenceOutsideRepository],
            graph.Warnings.Select(warning => warning.Code));
    }

    [Theory]
    [InlineData("""{ "test": { "runner": "Microsoft.Testing.Platform" } } // comment""", true)]
    [InlineData("""{ "test": { "runner": "VSTest" }, "sdk": { "rollForward": "latestMajor" } }""", false)]
    public async Task Global_json_selects_the_platform_of_test_projects_only(string json, bool usesMtp)
    {
        _folder.Write("global.json", json);
        _folder.Write("lib/Lib.csproj", Library());
        _folder.Write("test/Test.csproj", Library(XunitOnVsTest));

        var graph = await ReadAsync(projects: ["lib/Lib.csproj", "test/Test.csproj"]);

        Assert.Equal([false, usesMtp], graph.Projects.Select(project => project.UsesMtp));
    }

    [Theory]
    [InlineData("a.cs", "[Fact]", true)]
    [InlineData("a.cs", "[Xunit.Fact(Skip = \"x\")]", true)]
    [InlineData("a.cs", "[Trait(\"a\", \"b\"), Theory]", true)]
    [InlineData("a.cs", "[global::Xunit.FactAttribute]", true)]
    [InlineData("a.cs", "List<Fact> facts; [Factory] [SkippableFact]", false)]
    [InlineData("a.fs", "[<Fact>]", true)]
    [InlineData("a.vb", "<Fact>", true)]
    [InlineData("a.txt", "[Fact]", false)]
    public void Finds_test_attributes(string name, string text, bool found) =>
        Assert.Equal(found, TestAttributes.ExistIn([_folder.Write(name, text), Path.Combine(_folder.Path, "gone.cs")]));
}
