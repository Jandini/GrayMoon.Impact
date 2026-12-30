using System.Diagnostics;
using GrayMoon.Impact.Core.Indexing;
using Spectre.Console;

namespace GrayMoon.Impact.Cli.Output;

internal enum IndexProgressMode { Auto, Plain, None }

/// <summary>Presentation only. Keep stdout and the existing recording messages
/// stable for scripts. No extra discovery, no guessed test totals or ETA.</summary>
internal sealed class IndexProgressDisplay(CliEnvironment environment, IndexProgressMode mode, bool noColor)
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<string> _messages = [];
    private IndexRecordingProgress _state = new(IndexRecordingPhase.Discovering);
    private readonly Dictionary<string, (IndexRecordingProgress State, TimeSpan PhaseStart, TimeSpan? LastCompletion)> _active = new(StringComparer.Ordinal);
    private TimeSpan _phaseStart;
    private TimeSpan _lastPrinted;
    private TimeSpan? _lastCaseCompletion;

    internal async Task<T> TrackAsync<T>(Func<Action<string>, Action<IndexRecordingProgress>?, Task<T>> action)
    {
        if (mode == IndexProgressMode.None)
            return await action(WriteMessage, null).ConfigureAwait(false);

        if (mode == IndexProgressMode.Plain || environment.IsCi || !environment.IsErrorInteractive || !environment.IsOutputInteractive)
        {
            lock (_gate) Print();
            var task = action(WriteMessage, state => Observe(state, plain: true));
            while (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) != task)
                PrintHeartbeat();
            return await task.ConfigureAwait(false);
        }

        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(environment.Error),
            Ansi = AnsiSupport.Detect,
            ColorSystem = noColor ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
            Interactive = InteractionSupport.Yes,
        });
        try
        {
            return await console.Status().StartAsync(Markup.Escape(Render(_state, TimeSpan.Zero, TimeSpan.Zero)),
                async context =>
                {
                    var task = action(message => { lock (_gate) _messages.Add(message); },
                        state => Observe(state, plain: false));
                    while (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) != task)
                    {
                        string text;
                        lock (_gate) text = RenderCurrent();
                        context.Status(Markup.Escape(text));
                    }
                    return await task.ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally
        {
            // Spectre owns the terminal only during the live status. Replay the
            // stable per-project timings and warnings once the display closes.
            lock (_gate)
                foreach (var message in _messages) environment.Error.WriteLine(TextCleaner.Clean(message));
        }
    }

    private void WriteMessage(string message)
    {
        lock (_gate) environment.Error.WriteLine(TextCleaner.Clean(message));
    }

    private void Observe(IndexRecordingProgress state, bool plain)
    {
        lock (_gate)
        {
            var changed = state.Phase != _state.Phase || state.Project != _state.Project ||
                state.Detail != _state.Detail;
            if (state.Phase != _state.Phase || state.Project != _state.Project)
            {
                _phaseStart = _clock.Elapsed;
                _lastCaseCompletion = null;
            }
            if (state.Phase == IndexRecordingPhase.RecordingTests && state.CasesCompleted > 0 &&
                state.CasesCompleted != _state.CasesCompleted)
                _lastCaseCompletion = _clock.Elapsed;
            _state = state;
            if (state.Project is { } project)
            {
                if (_active.TryGetValue(project, out var previous))
                    changed = state.Phase != previous.State.Phase || state.Detail != previous.State.Detail;
                if (state.Phase is IndexRecordingPhase.ProjectCompleted or IndexRecordingPhase.ProjectFailed or IndexRecordingPhase.ProjectResumed)
                    _active.Remove(project);
                else
                {
                    var now = _clock.Elapsed;
                    var old = _active.GetValueOrDefault(project);
                    var samePhase = old.State?.Phase == state.Phase;
                    var last = samePhase ? old.LastCompletion : null;
                    if (state.CasesCompleted > 0 && state.CasesCompleted != old.State?.CasesCompleted) last = now;
                    _active[project] = (state, samePhase ? old.PhaseStart : now, last);
                }
            }
            if (plain && changed)
                Print();
        }
    }

    private void PrintHeartbeat()
    {
        lock (_gate)
            if (_clock.Elapsed - _lastPrinted >= TimeSpan.FromSeconds(10)) Print();
    }

    private void Print()
    {
        environment.Error.WriteLine(RenderCurrent().Replace("\n", " | "));
        _lastPrinted = _clock.Elapsed;
    }

    private string RenderCurrent()
    {
        var elapsed = _clock.Elapsed;
        if (_active.Count > 0)
        {
            var lines = _active.Values.OrderBy(p => p.State.ProjectNumber).Select(p =>
                Render(p.State with { RecordedProjects = _state.RecordedProjects, FailedProjects = _state.FailedProjects,
                    RecordedMethods = _state.RecordedMethods }, elapsed, elapsed - p.PhaseStart,
                    p.LastCompletion is { } completion ? elapsed - completion : null));
            return string.Join("\n", lines);
        }
        return Render(_state, elapsed, elapsed - _phaseStart, _lastCaseCompletion is { } completed ? elapsed - completed : null);
    }

    private static string Duration(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    internal static string Render(IndexRecordingProgress state, TimeSpan elapsed, TimeSpan phaseElapsed, TimeSpan? sinceLastCompletion = null)
    {
        var phase = state.Phase switch
        {
            IndexRecordingPhase.Discovering => "Discovering test projects",
            IndexRecordingPhase.Building => "Building test project",
            IndexRecordingPhase.EvaluatingOutputs => "Resolving assembly outputs",
            IndexRecordingPhase.CopyingOutputs => "Copying private test outputs",
            IndexRecordingPhase.Weaving => "Instrumenting assemblies",
            IndexRecordingPhase.Ready => "Prepared; waiting for batch execution",
            IndexRecordingPhase.RecordingTests => "Recording tests",
            IndexRecordingPhase.Reconciling => "Reconciling test identities and dependencies",
            IndexRecordingPhase.ProjectCompleted => "Project recorded",
            IndexRecordingPhase.ProjectResumed => "Project restored from checkpoint",
            IndexRecordingPhase.ProjectFailed => "Project recording failed",
            IndexRecordingPhase.Validating => "Validating unchanged repository inputs",
            IndexRecordingPhase.WritingIndex => "Writing compact index",
            IndexRecordingPhase.Completed => state.FailedProjects == 0 ? "Recording complete" : "Recording incomplete",
            _ => state.Phase.ToString(),
        };
        var text = $"Index | elapsed {Duration(elapsed)}";
        if (state.ProjectCount > 0)
            text += $" | {state.RecordedProjects + state.FailedProjects}/{state.ProjectCount} projects processed" +
                $" ({state.RecordedProjects} recorded, {state.FailedProjects} failed)" +
                $" | {state.RecordedMethods:N0} methods recorded";
        if (state.Project is not null)
            text += $"\nProject {state.ProjectNumber}/{state.ProjectCount}: {TextCleaner.Clean(state.Project)}";
        text += $"\n{phase} ({Duration(phaseElapsed)})";
        if (state.Detail is not null) text += $" | {TextCleaner.Clean(state.Detail)}";
        if (state.Phase == IndexRecordingPhase.RecordingTests)
            text += state.CasesCompleted is { } completed
                ? $" | {completed:N0} test cases completed (collector events), {state.CasesStarted ?? 0:N0} started"
                : " | waiting for test collector";
        if (state.Phase == IndexRecordingPhase.RecordingTests && state.CurrentTest is { Length: > 0 } name)
            text += $"\nLast reported active test: {TextCleaner.Clean(name)}";
        if (state.Phase == IndexRecordingPhase.RecordingTests && sinceLastCompletion is { } since)
            text += $" | last completion {Duration(since)} ago";
        return text;
    }
}
