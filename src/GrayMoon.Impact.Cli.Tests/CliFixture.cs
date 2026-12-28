using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Cli.Tests;

/// <summary>Runs a command in this process and keeps its text.</summary>
internal sealed class CliFixture(string folder)
{
    public Dictionary<string, string> Variables { get; } = [];

    public bool IsInteractive { get; init; }

    public IProcessGate Gate { get; init; } = new ProcessGate();

    public async Task<(int ExitCode, string Out, string Error)> RunAsync(string[] arguments, CancellationToken cancellationToken = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var environment = new CliEnvironment(output, error, IsInteractive, IsErrorInteractive: false, folder, Variables.GetValueOrDefault, Gate);
        var exitCode = await new CliApplication(environment).RunAsync(arguments, cancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }
}
