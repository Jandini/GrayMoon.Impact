using System.ComponentModel;
using System.Diagnostics;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>For Linux and macOS. The stop follows the parent ids, so it does not find a program whose parent already ended.</summary>
internal sealed class PortableChildProcess(ProcessStartInfo start) : ChildProcess
{
    private readonly Process _process = Process.Start(start) ?? throw new Win32Exception("The system gave no process.");

    public override int Id => _process.Id;

    public override StreamWriter Input => _process.StandardInput;

    public override StreamReader Output => _process.StandardOutput;

    public override StreamReader Error => _process.StandardError;

    public override int ExitCode => _process.ExitCode;

    public override Task WaitForExitAsync(CancellationToken cancellationToken) => _process.WaitForExitAsync(cancellationToken);

    public override void Stop()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // The program or a child ended by itself while the tree was read. The caller waits for the end.
        }
    }

    public override void Dispose() => _process.Dispose();
}
