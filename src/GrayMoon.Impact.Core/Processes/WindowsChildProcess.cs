using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>
/// Starts a program inside a job object, which then contains each program it starts. <see cref="Process"/> cannot do
/// this: a program that joins a job after its start can already have children outside the job, and
/// <see cref="Process.Kill(bool)"/> loses a child whose parent already ended.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsChildProcess : ChildProcess
{
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateNoWindow = 0x08000000;
    private const int UseStandardHandles = 0x00000100;
    private const nuint AttributeHandleList = 0x00020002;
    private const nuint AttributeJobList = 0x0002000D;

    private readonly JobHandle _job;
    private readonly SafeProcessHandle _process;

    public WindowsChildProcess(ProcessStartInfo start)
    {
        var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var job = CreateJobObject(0, 0);
        try
        {
            if (job.IsInvalid)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            (_process, Id) = Create(start, job, input, output, error);
        }
        catch
        {
            job.Dispose();
            input.Dispose();
            output.Dispose();
            error.Dispose();
            throw;
        }
        finally
        {
            // The program has its own copies. An open copy here would hide the end of the pipes.
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
        }

        _job = job;
        Input = new StreamWriter(input, start.StandardInputEncoding) { AutoFlush = true };
        Output = new StreamReader(output, start.StandardOutputEncoding!);
        Error = new StreamReader(error, start.StandardErrorEncoding!);
    }

    public override int Id { get; }

    public override StreamWriter Input { get; }

    public override StreamReader Output { get; }

    public override StreamReader Error { get; }

    public override int ExitCode =>
        GetExitCodeProcess(_process, out var code) ? code : throw new Win32Exception(Marshal.GetLastPInvokeError());

    public override async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        using var ended = new ProcessWaitHandle(_process);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(ended, (_, _) => completion.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    public override void Stop()
    {
        if (!TerminateJobObject(_job, 1))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public override void Dispose()
    {
        Output.Dispose();
        Error.Dispose();
        try
        {
            Input.Dispose();
        }
        catch (IOException)
        {
            // The program ended before it read all input.
        }

        _process.Dispose();
        _job.Dispose();
    }

    private static unsafe (SafeProcessHandle Process, int Id) Create(
        ProcessStartInfo start,
        JobHandle job,
        AnonymousPipeServerStream input,
        AnonymousPipeServerStream output,
        AnonymousPipeServerStream error)
    {
        // Only these handles go to the program, also when a different thread starts a program at the same moment.
        var handles = stackalloc nint[]
        {
            input.ClientSafePipeHandle.DangerousGetHandle(),
            output.ClientSafePipeHandle.DangerousGetHandle(),
            error.ClientSafePipeHandle.DangerousGetHandle(),
        };
        var jobs = stackalloc nint[] { job.DangerousGetHandle() };

        nuint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        var attributes = (nint)NativeMemory.Alloc(size);
        var initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(attributes, 2, 0, ref size);
            if (!initialized
                || !UpdateProcThreadAttribute(attributes, 0, AttributeHandleList, handles, (nuint)(3 * sizeof(nint)), 0, 0)
                || !UpdateProcThreadAttribute(attributes, 0, AttributeJobList, jobs, (nuint)sizeof(nint), 0, 0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var startup = new StartupInfo
            {
                Size = sizeof(StartupInfo),
                Flags = UseStandardHandles,
                Input = handles[0],
                Output = handles[1],
                Error = handles[2],
                Attributes = attributes,
            };
            // The system can write into the command line.
            var commandLine = (WindowsCommandLine.Create(start.FileName, start.ArgumentList) + '\0').ToCharArray();
            fixed (char* command = commandLine)
            fixed (char* environment = EnvironmentBlock(start.Environment))
            {
                if (!CreateProcess(
                        start.FileName,
                        command,
                        0,
                        0,
                        inheritHandles: true,
                        CreateUnicodeEnvironment | ExtendedStartupInfoPresent | CreateNoWindow,
                        environment,
                        start.WorkingDirectory,
                        in startup,
                        out var created))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                CloseHandle(created.Thread);
                return (new SafeProcessHandle(created.Process, ownsHandle: true), created.ProcessId);
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(attributes);
            NativeMemory.Free((void*)attributes);
        }
    }

    private static string EnvironmentBlock(IDictionary<string, string?> variables)
    {
        var block = new StringBuilder();
        foreach (var (name, value) in variables.OrderBy(variable => variable.Key, StringComparer.OrdinalIgnoreCase))
            block.Append(name).Append('=').Append(value).Append('\0');
        return block.Append('\0').ToString();
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial JobHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(JobHandle job, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, void* value, nuint size, nint previous, nint returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcess(
        string program,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags,
        char* environment,
        string workingDirectory,
        in StartupInfo startup,
        out ProcessInformation created);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>STARTUPINFOEXW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int WidthInCharacters;
        public int HeightInCharacters;
        public int Fill;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint Input;
        public nint Output;
        public nint Error;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    private sealed class JobHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }
}
