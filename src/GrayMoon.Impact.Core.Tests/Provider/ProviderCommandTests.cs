using GrayMoon.Impact.Core.Provider;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Provider;

public sealed class ProviderCommandTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Starts_the_script_of_an_npm_installation_without_the_command_shell()
    {
        if (!OperatingSystem.IsWindows())
            return;

        _folder.Write("npm/codegraph.cmd", "");
        var node = _folder.Write("node/node.exe", "");
        var path = $"{_folder.Path}\\npm;{_folder.Path}\\node";
        Assert.Null(ProviderCommand.Find(path));
        var script = _folder.Write("npm/node_modules/@colbymchenry/codegraph/npm-shim.js", "");

        var command = ProviderCommand.Find(path)!;

        Assert.Equal(Path.GetFullPath(node), command.Program);
        Assert.Equal(Path.GetFullPath(script), Assert.Single(command.FirstArguments));
        Assert.Equal("1", command.Create(_folder.Path, TimeSpan.FromSeconds(1)).Environment["DO_NOT_TRACK"]);
    }

    [Fact]
    public void Prefers_a_program_and_accepts_a_missing_provider()
    {
        var program = _folder.Write(OperatingSystem.IsWindows() ? "codegraph.exe" : "codegraph", "");

        Assert.Equal(program, ProviderCommand.Find(_folder.Path)!.Program);
        Assert.Null(ProviderCommand.Find(""));
        Assert.Null(ProviderCommand.Find(null));
    }
}
