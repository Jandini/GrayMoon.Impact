using System.ComponentModel;
using System.Diagnostics;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>
/// A started program with the programs it started. A normal end stops none of them, because a build server that the
/// program started can serve the next build.
/// </summary>
internal abstract class ChildProcess : IDisposable
{
    public abstract int Id { get; }

    public abstract StreamWriter Input { get; }

    public abstract StreamReader Output { get; }

    public abstract StreamReader Error { get; }

    /// <summary>Only after the end of the program.</summary>
    public abstract int ExitCode { get; }

    /// <exception cref="Win32Exception">The program cannot start.</exception>
    public static ChildProcess Start(ProcessStartInfo start) =>
        OperatingSystem.IsWindows() ? new WindowsChildProcess(start) : new PortableChildProcess(start);

    public abstract Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>Stops the program and all programs it started.</summary>
    public abstract void Stop();

    public abstract void Dispose();
}
