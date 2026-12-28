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
}
