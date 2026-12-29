using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Projects;

/// <summary>How the tool starts the .NET SDK.</summary>
internal static class DotnetCommand
{
    /// <summary>
    /// A "dotnet" command gives these paths to its children, for example to a test run that starts this tool. They
    /// select the SDK of the parent, not the one of the repository. A build node that stays alive would keep files of
    /// the repository open.
    /// </summary>
    private static readonly Dictionary<string, string?> Variables = new()
    {
        ["MSBuildSDKsPath"] = null,
        ["MSBuildExtensionsPath"] = null,
        ["MSBUILD_EXE_PATH"] = null,
        ["MSBuildLoadMicrosoftTargetsReadOnly"] = null,
        ["DOTNET_CLI_CONTEXT_VERBOSE"] = null,
        ["MSBUILDDISABLENODEREUSE"] = "1",
        ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
        ["DOTNET_NOLOGO"] = "1",
    };

    public static ProcessRequest Create(string root, TimeSpan? timeout, params IReadOnlyList<string> arguments) =>
        new("dotnet", arguments, root)
        {
            Timeout = timeout,
            Environment = Variables,
            OutputLimit = arguments.FirstOrDefault() is "msbuild" ? 16 * 1024 * 1024 : 2 * 1024 * 1024,
        };

    /// <summary>The last lines with text, because the SDK writes its error after its normal output.</summary>
    public static string LastLines(ProcessResult result, int count = 3)
    {
        var lines = (result.Output + "\n" + result.Error).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(Environment.NewLine, lines.TakeLast(count));
    }
}
