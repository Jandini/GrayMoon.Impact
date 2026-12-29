using System.Runtime.InteropServices;
using System.Text;
using GrayMoon.Impact.Cli;
using GrayMoon.Impact.Core.Processes;

using var cancel = new CancellationTokenSource();

// The first signal stops the child processes and still writes the report. A second one ends this process at once.
void Stop(PosixSignalContext context)
{
    if (cancel.IsCancellationRequested)
        return;
    context.Cancel = true;
    cancel.Cancel();
}

using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

var encoding = Console.OutputEncoding;
try
{
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    return await new CliApplication(new CliEnvironment(
        Console.Out,
        Console.Error,
        !Console.IsOutputRedirected,
        !Console.IsErrorRedirected,
        Directory.GetCurrentDirectory(),
        Environment.GetEnvironmentVariable,
        new ProcessGate())).RunAsync(args, cancel.Token);
}
finally
{
    // The setting belongs to the terminal window, not to this process.
    Console.OutputEncoding = encoding;
}
