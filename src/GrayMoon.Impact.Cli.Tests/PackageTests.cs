using System.Runtime.CompilerServices;
using System.Text.Json;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Cli.Tests;

/// <summary>GI-70 to GI-72: creates the package, installs it from a folder and starts the installed command.</summary>
public sealed class PackageTests : IDisposable
{
    private const string Version = "1.2.3-test.4";

    private readonly TempFolder _folder = new();
    private readonly GitFixture _git = new();

    public void Dispose()
    {
        _git.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task The_command_works_as_a_global_tool_and_from_a_local_manifest()
    {
        var project = Path.GetFullPath(Path.Combine(SourceFolder(), "..", "GrayMoon.Impact.Cli", "GrayMoon.Impact.Cli.csproj"));
        await RunAsync(_folder.Path, "dotnet", "pack", project, "--output", _folder.Path, "--artifacts-path", Path.Combine(_folder.Path, "build"), $"-p:Version={Version}");
        Assert.Equal([$"GrayMoon.Impact.{Version}.nupkg"], Directory.EnumerateFiles(_folder.Path, "*.nupkg").Select(Path.GetFileName));

        // Only the folder is a source, so a package with the same name from the internet cannot make the test pass.
        _folder.Write("work/nuget.config", $"<configuration><packageSources><clear /><add key=\"folder\" value=\"{_folder.Path}\" /></packageSources></configuration>");
        var work = Path.Combine(_folder.Path, "work");
        await RunAsync(work, "dotnet", "tool", "install", "GrayMoon.Impact", "--global", "--version", Version);
        await RunAsync(work, "dotnet", "new", "tool-manifest");
        await RunAsync(work, "dotnet", "tool", "install", "GrayMoon.Impact", "--version", Version);
        _git.Commit();
        _git.Write("README.md", "text");

        var command = Path.Combine(_folder.Path, "home", ".dotnet", "tools", OperatingSystem.IsWindows() ? "gm-impact.exe" : "gm-impact");
        Assert.Equal(Version, (await RunAsync(work, command, "--version")).Trim());
        Assert.Equal(Version, (await RunAsync(work, "dotnet", "gm-impact", "--version")).Trim());
        foreach (var output in new[] { await RunAsync(work, command, "analyze", "--path", _git.Root, "--format", "json"), await RunAsync(work, "dotnet", "gm-impact", "analyze", "--path", _git.Root, "--format", "json") })
        {
            var document = JsonDocument.Parse(output).RootElement;
            Assert.Equal((Version, "noAffectedTests"), (document.GetProperty("toolVersion").GetString(), document.GetProperty("outcome").GetString()));
        }
    }

    /// <summary>The global tools and the packages of the person stay as they are, and also the PATH.</summary>
    private async Task<string> RunAsync(string folder, string program, params string[] arguments)
    {
        var result = await new ProcessGate().RunAsync(
            new ProcessRequest(program, arguments, folder)
            {
                Timeout = TimeSpan.FromMinutes(5),
                Environment = new Dictionary<string, string?>
                {
                    ["DOTNET_CLI_HOME"] = Path.Combine(_folder.Path, "home"),
                    ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false",
                    ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                    ["DOTNET_NOLOGO"] = "1",
                    ["MSBUILDDISABLENODEREUSE"] = "1",
                    ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
                    ["NUGET_PACKAGES"] = program == "dotnet" && arguments[0] == "pack" ? null : Path.Combine(_folder.Path, "packages"),
                },
            },
            default);
        Assert.True(result.Succeeded, $"{program} {string.Join(' ', arguments)}\n{result.Output}{result.Error}");
        return result.Output;
    }

    private static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
