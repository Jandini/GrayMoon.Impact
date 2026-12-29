namespace GrayMoon.Impact.Core.Processes;

/// <summary>One start of an external program. Arguments stay separate, so no value can become an option or a command.</summary>
public sealed record ProcessRequest(string Program, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    /// <summary>The time limit, or null for no limit.</summary>
    public TimeSpan? Timeout { get; init; }

    public string? StandardInput { get; init; }

    /// <summary>Optional operation-specific limit on retained standard output characters.</summary>
    public int? OutputLimit { get; init; }

    /// <summary>Variables to set, or to remove when the value is null.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();
}

/// <summary>The result of a program that started. A time limit is a result, not an exception, because each adapter gives it a different meaning.</summary>
/// <param name="ExitCode">The exit code, or -1 when the time limit stopped the program.</param>
/// <param name="OutputComplete">False when the output was over the limit or its pipe did not close. Such output is not safe to parse.</param>
public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut, bool OutputComplete)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && OutputComplete;
}

public interface IProcessGate
{
    /// <exception cref="ImpactException">The program does not exist or cannot start.</exception>
    /// <exception cref="OperationCanceledException">The person cancelled. The process tree is stopped.</exception>
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}
