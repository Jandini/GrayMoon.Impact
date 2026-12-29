using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace GrayMoon.Impact.Core.Processes;

/// <summary>The one class that starts external programs.</summary>
public sealed class ProcessGate : IProcessGate
{
    /// <summary>Output is data for a parser, so its limit is high and a longer output is marked as not complete.</summary>
    internal const int MaxOutputCharacters = 16 * 1024 * 1024;

    /// <summary>Error text is only for a diagnostic message.</summary>
    internal const int MaxErrorCharacters = 1024 * 1024;

    /// <summary>
    /// How long to read after the program ended. A program it started, such as a build server, can hold the pipe open
    /// for minutes, so the end of the pipe is not a sign that is safe to wait for.
    /// </summary>
    internal static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly int _maxOutput;
    private readonly Action? _started;

    public ProcessGate() : this(MaxOutputCharacters)
    {
    }

    /// <param name="started">For tests: runs directly after a program started, where a busy computer can cause a delay.</param>
    internal ProcessGate(int maxOutput, Action? started = null)
    {
        _maxOutput = maxOutput;
        _started = started;
    }

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var process = Start(request);
        _started?.Invoke();
        var output = new BoundedReader(process.Output, Math.Min(_maxOutput, request.OutputLimit ?? _maxOutput));
        var error = new BoundedReader(process.Error, MaxErrorCharacters);
        var input = WriteInputAsync(process, request.StandardInput);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (request.Timeout is { } timeout)
            limit.CancelAfter(timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            timedOut = true;
        }

        var drained = Task.WhenAll(output.Completion, error.Completion, input);
        await Task.WhenAny(drained, Task.Delay(DrainLimit, CancellationToken.None)).ConfigureAwait(false);

        return new ProcessResult(
            timedOut ? -1 : process.ExitCode,
            output.Text,
            error.Text,
            timedOut,
            output.IsComplete);
    }

    private static ChildProcess Start(ProcessRequest request)
    {
        var path = ProgramLocator.Find(request.Program, Environment.GetEnvironmentVariable("PATH"))
            ?? throw new ImpactException(ImpactExitCode.Prerequisite, $"The program '{request.Program}' was not found in PATH.");

        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = request.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in request.Arguments)
            start.ArgumentList.Add(argument);
        foreach (var (name, value) in request.Environment)
        {
            if (value is null)
                start.Environment.Remove(name);
            else
                start.Environment[name] = value;
        }

        try
        {
            return ChildProcess.Start(start);
        }
        catch (Win32Exception ex)
        {
            throw new ImpactException(ImpactExitCode.Prerequisite, $"The program '{path}' did not start: {ex.Message}", ex);
        }
    }

    private static async Task WriteInputAsync(ChildProcess process, string? text)
    {
        try
        {
            if (text is not null)
                await process.Input.WriteAsync(text).ConfigureAwait(false);
            process.Input.Close();
        }
        catch (IOException)
        {
            // The program ended before it read all input. Its exit code tells the adapter if that was an error.
        }
    }

    private static async Task StopAsync(ChildProcess process)
    {
        process.Stop();
        using var limit = new CancellationTokenSource(DrainLimit);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            throw new ImpactException(ImpactExitCode.BuildOrRunner, $"The process {process.Id} did not stop.", ex);
        }
    }

    /// <summary>Reads a pipe to its end, so the program never blocks, but keeps only a limited quantity.</summary>
    private sealed class BoundedReader
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _lock = new();
        private readonly int _limit;
        private bool _overLimit;

        public BoundedReader(StreamReader reader, int limit)
        {
            _limit = limit;
            // A read of a pipe blocks its thread until the program writes. On threads of the pool, some programs at the
            // same time would keep the time limits and the cancellation waiting for a free thread.
            Completion = Task.Factory.StartNew(() => Read(reader), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public Task Completion { get; }

        public bool IsComplete
        {
            get
            {
                lock (_lock)
                    return Completion.IsCompletedSuccessfully && !_overLimit;
            }
        }

        public string Text
        {
            get
            {
                lock (_lock)
                    return _text.ToString();
            }
        }

        private void Read(StreamReader reader)
        {
            var buffer = new char[16 * 1024];
            while (true)
            {
                int count;
                try
                {
                    count = reader.Read(buffer);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or IOException or OperationCanceledException)
                {
                    lock (_lock)
                        _overLimit = true;
                    return;
                }

                if (count == 0)
                    return;

                lock (_lock)
                {
                    var room = Math.Min(count, _limit - _text.Length);
                    _text.Append(buffer, 0, room);
                    _overLimit |= room < count;
                }
            }
        }
    }
}
