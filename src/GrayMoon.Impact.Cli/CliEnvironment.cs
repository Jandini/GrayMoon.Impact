using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Cli;

/// <summary>What a command uses from outside, so that a test can replace it.</summary>
internal sealed record CliEnvironment(
    TextWriter Out,
    TextWriter Error,
    bool IsOutputInteractive,
    bool IsErrorInteractive,
    string CurrentDirectory,
    Func<string, string?> GetVariable,
    IProcessGate Gate)
{
    public bool IsCi => string.Equals(GetVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    public bool NoColor => !string.IsNullOrEmpty(GetVariable("NO_COLOR"));
}
