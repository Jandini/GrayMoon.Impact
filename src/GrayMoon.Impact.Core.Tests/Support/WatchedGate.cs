using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>Calls an action, one at a time, before each read of a project.</summary>
internal sealed class WatchedGate(Action<int> beforeRead) : IProcessGate
{
    private readonly ProcessGate _gate = new();
    private readonly Lock _lock = new();

    public int ProjectReads { get; private set; }

    public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        if (request.Program == "dotnet" && request.Arguments[0] == "msbuild")
        {
            lock (_lock)
                beforeRead(++ProjectReads);
        }

        return _gate.RunAsync(request, cancellationToken);
    }
}
