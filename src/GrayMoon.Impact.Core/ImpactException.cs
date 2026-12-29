namespace GrayMoon.Impact.Core;

/// <summary>The exit codes of the command. No other code exists.</summary>
public enum ImpactExitCode
{
    Success = 0,
    TestFailed = 1,
    CommandLine = 2,
    Prerequisite = 3,
    BuildOrRunner = 4,
    Analysis = 5,
    Cancelled = 130,
}

/// <summary>A condition that ends the command with a known exit code. The message is for the person.</summary>
public sealed class ImpactException(ImpactExitCode exitCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ImpactExitCode ExitCode { get; } = exitCode;
}
