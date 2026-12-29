using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Tests.Support;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Projects;

/// <summary>The test platform of a project is only known after a restore. These are the platform fixtures of the evidence.</summary>
public sealed class ProjectRestoreTests : IDisposable
{
    private const string Executable = "<OutputType>Exe</OutputType>";

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Task<ProjectGraph> ReadAsync(bool restore, params string[] projects) =>
        new ProjectReader(new ProcessGate()).ReadAsync(new ProjectReadRequest(_folder.Path, projects) { AllowRestore = restore }, default);

    [Fact]
    public async Task Recognizes_each_test_platform()
    {
        void Add(string name, string items, string properties, string code)
        {
            _folder.Write($"{name}/{name}.csproj", Library(items, properties));
            _folder.Write($"{name}/T.cs", code);
        }

        const string v3OnVsTest = XunitV3 + """<PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" /><PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />""";
        const string main = "public static class Helper { public static int Number => 1; }";
        Add("Helper", XunitV3, Executable, main);
        Add("Indirect", Reference("../Vs/Vs.csproj"), "", OneTest);
        Add("OnlyV3", XunitV3, Executable, OneTest);
        Add("Option", v3OnVsTest, Executable + "<TestingPlatformDotnetTestSupport>True</TestingPlatformDotnetTestSupport>", OneTest);
        Add("Vs", XunitOnVsTest, "", OneTest);
        Add("VsV3", v3OnVsTest, Executable, OneTest);

        var graph = await ReadAsync(true, [.. new[] { "Helper", "Indirect", "OnlyV3", "Option", "Vs", "VsV3" }.Select(name => $"{name}/{name}.csproj")]);

        Assert.Equal(
            ["Helper -", "Indirect -", "OnlyV3 mtp", "Option mtp", "Vs vstest", "VsV3 vstest"],
            graph.Projects.Select(project => $"{project.Folder} {(project.UsesMtp ? "mtp" : project.IsTestProject ? "vstest" : "-")}"));
        Assert.Equal(
            [("Helper/Helper.csproj", WarningCodes.MtpWithoutTests), ("Indirect/Indirect.csproj", WarningCodes.TestPackagesIndirect)],
            graph.Warnings.Select(warning => (warning.Path, warning.Code)));
    }

    [Fact]
    public async Task A_test_package_that_is_newer_than_the_restore_makes_the_restore_old()
    {
        _folder.Write("t/T.csproj", Library());
        Assert.False(Assert.Single((await ReadAsync(true, "t/T.csproj")).Projects).IsTestProject);
        _folder.Write("t/T.csproj", Library(XunitOnVsTest));

        var analyzed = await ReadAsync(false, "t/T.csproj");
        var restored = await ReadAsync(true, "t/T.csproj");

        Assert.True(Assert.Single(analyzed.Projects).IsTestProject);
        Assert.Equal(WarningCodes.ProjectNotRestored, Assert.Single(analyzed.Warnings).Code);
        Assert.True(Assert.Single(restored.Projects).IsTestProject);
        Assert.Empty(restored.Warnings);
    }

    [Fact]
    public async Task Without_permission_it_starts_no_restore_and_a_failed_restore_is_a_build_error()
    {
        _folder.Write("t/T.csproj", Library("""<PackageReference Include="GrayMoon.No.Such.Package" Version="1.0.0" />"""));
        _folder.Write("nuget.config", """<configuration><packageSources><clear /></packageSources></configuration>""");

        await ReadAsync(false, "t/T.csproj");
        Assert.False(Directory.Exists(Path.Combine(_folder.Path, "t/obj")));
        var error = await Assert.ThrowsAsync<ImpactException>(() => ReadAsync(true, "t/T.csproj"));

        Assert.Equal(ImpactExitCode.BuildOrRunner, error.ExitCode);
        Assert.Contains("t/T.csproj", error.Message);
    }

    [Fact]
    public async Task Restores_a_referenced_project_only_when_the_restore_of_its_dependent_did_not()
    {
        _folder.Write("lib/Lib.csproj", Library());
        _folder.Write("mid/Mid.csproj", Library(Reference("../lib/Lib.csproj")));
        _folder.Write("odd/Odd.csproj", Library());
        _folder.Write("t/T.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>{XunitOnVsTest}{Reference("../mid/Mid.csproj")}</ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Odd'">{Reference("../odd/Odd.csproj")}</ItemGroup>
            </Project>
            """);
        var gate = new RestoreGate();
        var request = new ProjectReadRequest(_folder.Path, ["lib/Lib.csproj", "mid/Mid.csproj", "odd/Odd.csproj", "t/T.csproj"]) { AllowRestore = true, Configuration = "Odd" };

        var graph = await new ProjectReader(gate).ReadAsync(request, default);

        // "dotnet restore" gets no configuration, so it does not see the reference of the configuration "Odd".
        Assert.Equal(["T.csproj", "Odd.csproj"], gate.Restored);
        Assert.Empty(graph.Warnings);
        Assert.Equal(["mid/Mid.csproj", "odd/Odd.csproj"], graph.Projects.Single(project => project.IsTestProject).References);
        Assert.True(File.Exists(Path.Combine(_folder.Path, "lib/obj/project.assets.json")));
    }

    private sealed class RestoreGate : IProcessGate
    {
        private readonly ProcessGate _gate = new();

        public List<string> Restored { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
        {
            if (request.Arguments[0] == "restore")
                Restored.Add(Path.GetFileName(request.Arguments[1]));
            return _gate.RunAsync(request, cancellationToken);
        }
    }
}
