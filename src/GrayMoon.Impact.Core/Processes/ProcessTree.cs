using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>
/// Stops a program and all programs it started. <see cref="Process.Kill(bool)"/> follows the parent ids, so on Windows
/// it loses a child whose parent already ended. A job object keeps each descendant. A normal end stops nothing, because
/// a build server that the program started can serve the next build.
/// </summary>
internal sealed partial class ProcessTree : IDisposable
{
    private readonly Process _process;
    private readonly SafeJobHandle? _job;

    public ProcessTree(Process process)
    {
        _process = process;
        if (!OperatingSystem.IsWindows())
            return;

        var job = CreateJobObject(0, 0);
        // A program that already ended cannot join a job, and then there is nothing to stop.
        if (!job.IsInvalid && AssignProcessToJobObject(job, process.SafeHandle))
            _job = job;
        else
            job.Dispose();
    }

    public void Stop()
    {
        if (_job is not null && TerminateJobObject(_job, 1))
            return;

        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // The program or a child ended by itself while the tree was read. The caller waits for the end.
        }
    }

    public void Dispose() => _job?.Dispose();

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW")]
    private static partial SafeJobHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeJobHandle job, uint exitCode);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    private sealed class SafeJobHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }
}
