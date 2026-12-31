using System.Diagnostics;
using GrayMoon.Impact.Core.Indexing;
using Spectre.Console;

namespace GrayMoon.Impact.Cli.Output;

internal enum IndexProgressMode { Auto, Plain, None }

/// <summary>Presentation only. Keep stdout and the existing recording messages
/// stable for scripts. No extra discovery, no guessed test totals or ETA.</summary>
internal sealed class IndexProgressDisplay(CliEnvironment environment, IndexProgressMode mode, bool noColor, string title = "Dependency index")
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<string> _messages = [];
    private IndexRecordingProgress _state = new(IndexRecordingPhase.Discovering);
    private readonly Dictionary<string, (IndexRecordingProgress State, TimeSpan PhaseStart, TimeSpan? LastCompletion)> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IndexRecordingProgress State, TimeSpan Duration)> _finished = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan> _projectStarts = new(StringComparer.Ordinal);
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
            return await console.Live(Dashboard()).AutoClear(true).StartAsync(
                async context =>
                {
                    var task = action(message => { lock (_gate) _messages.Add(message); },
                        state => Observe(state, plain: false));
                    while (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) != task)
                    {
                        Spectre.Console.Rendering.IRenderable frame;
                        lock (_gate) frame = Dashboard();
                        context.UpdateTarget(frame);
                    }
                    return await task.ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally
        {
            // One final index summary; run already has its own authoritative report.
            // Never replay the live progress as a second wall of messages.
            lock (_gate)
            {
                if (title == "Dependency index")
                {
                    console.Write(Dashboard(final: true));
                    console.WriteLine();
                }
                foreach (var message in _messages.Where(message => !Routine(message)))
                    environment.Error.WriteLine(TextCleaner.Clean(message));
            }
        }
    }

    private void WriteMessage(string message)
    {
        lock (_gate) environment.Error.WriteLine(TextCleaner.Clean(message));
    }

    internal void Observe(IndexRecordingProgress state, bool plain = false)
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
                _projectStarts.TryAdd(project, _clock.Elapsed);
                if (state.Phase is IndexRecordingPhase.ProjectCompleted or IndexRecordingPhase.ProjectFailed or IndexRecordingPhase.ProjectResumed)
                {
                    _active.Remove(project);
                    _finished[project] = (state, _clock.Elapsed - _projectStarts[project]);
                }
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

    private static bool Routine(string message) => message.StartsWith("Recording testhosts active:", StringComparison.Ordinal) ||
        message.StartsWith("Recording ", StringComparison.Ordinal) && (message.EndsWith(".csproj", StringComparison.Ordinal) ||
            message.StartsWith("Recording timing ", StringComparison.Ordinal) || message.StartsWith("Recording finished:", StringComparison.Ordinal)) ||
        message.StartsWith("Checkpoint saved:", StringComparison.Ordinal) || message.StartsWith("Reusing checkpoint ", StringComparison.Ordinal);

    internal Spectre.Console.Rendering.IRenderable Dashboard(bool final = false)
    {
        var elapsed = _clock.Elapsed;
        var total = _state.ProjectCount;
        var processed = _finished.Count;
        var complete = _finished.Values.Count(p => p.State.Phase != IndexRecordingPhase.ProjectFailed);
        var failed = processed - complete;
        var header = new Markup($"[bold]{Markup.Escape(title)}[/]  [grey]{Duration(elapsed)}[/]");
        var summary = total == 0 ? "Discovering projects" : $"{processed}/{total} projects processed  |  {complete} successful  |  {failed} failed";
        if (title == "Dependency index" && _state.RecordedMethods > 0) summary += $"  |  {_state.RecordedMethods:N0} methods";
        var phase = final && _state.Phase is not IndexRecordingPhase.Completed ? "Session ended; see result below" :
            _state.Project is not null ? $"{_active.Count} active / prepared projects" : Phase(_state.Phase);
        var table = new Table().Border(TableBorder.Simple).AddColumn("Project").AddColumn("Status").AddColumn("Progress").AddColumn("Project time");
        foreach (var project in _finished.Keys.Concat(_active.Keys).Distinct(StringComparer.Ordinal)
            .OrderBy(p => _finished.TryGetValue(p, out var done) ? done.State.ProjectNumber : _active[p].State.ProjectNumber))
        {
            var ended = _finished.TryGetValue(project, out var completed);
            var item = ended ? completed.State : _active[project].State;
            var duration = ended ? completed.Duration : elapsed - _projectStarts[project];
            var name = TextCleaner.Clean(Path.GetFileNameWithoutExtension(project));
            if (_finished.Keys.Concat(_active.Keys).Distinct(StringComparer.Ordinal).Count(p => Path.GetFileNameWithoutExtension(p) == Path.GetFileNameWithoutExtension(project)) > 1)
                name = TextCleaner.Clean(project);
            var status = item.Phase switch
            {
                IndexRecordingPhase.Building => "Build",
                IndexRecordingPhase.EvaluatingOutputs => "Resolve outputs",
                IndexRecordingPhase.CopyingOutputs => "Copy outputs",
                IndexRecordingPhase.Weaving => "Instrument",
                IndexRecordingPhase.Ready => "Ready",
                IndexRecordingPhase.RecordingTests => "Record tests",
                IndexRecordingPhase.Reconciling => "Reconcile",
                _ => Phase(item.Phase),
            };
            if (ended) status = item.Phase == IndexRecordingPhase.ProjectFailed ? "Failed" : item.Phase == IndexRecordingPhase.ProjectResumed ? "Resumed" : "Complete";
            var style = ended ? item.Phase == IndexRecordingPhase.ProjectFailed ? "red" : "green" : "cyan";
            var counts = item.Detail ?? (item.CasesCompleted is { } count ? $"{count:N0} completed" :
                item.Phase == IndexRecordingPhase.RecordingTests ? "Waiting for collector" : "—");
            if (item.CurrentTest is { Length: > 0 } test && !ended)
                counts += "\nLast: " + Short(test, 52);
            if (!ended && _active[project].LastCompletion is { } last && elapsed - last >= TimeSpan.FromSeconds(15))
                counts += "\nNo completion for " + Duration(elapsed - last);
            table.AddRow(Markup.Escape(name), $"[{style}]{Markup.Escape(status)}[/]", Markup.Escape(TextCleaner.CleanLines(counts)), Duration(duration));
        }
        var filled = total > 0 ? Math.Clamp(processed * 24 / total, 0, 24) : 0;
        var bar = new Markup($"[green]{new string('=', filled)}[/][grey]{new string('-', 24 - filled)}[/]");
        return new Rows(header, new Text(summary), bar, new Text(""), table, new Text(phase, new Style(Color.Grey)));
    }

    private static string Short(string text, int limit) => text.Length <= limit ? TextCleaner.Clean(text) : "…" + TextCleaner.Clean(text[^(limit - 1)..]);

    private string RenderCurrent()
    {
        var elapsed = _clock.Elapsed;
        if (_active.Count > 0)
        {
            var lines = _active.Values.OrderBy(p => p.State.ProjectNumber).Select(p =>
                string.Join("\n", Render(p.State, elapsed, elapsed - p.PhaseStart,
                    p.LastCompletion is { } completion ? elapsed - completion : null).Split('\n').Skip(1)));
            return $"{title} | elapsed {Duration(elapsed)} | {_state.RecordedProjects + _state.FailedProjects}/{_state.ProjectCount} projects processed\n" + string.Join("\n", lines);
        }
        return Render(_state, elapsed, elapsed - _phaseStart, _lastCaseCompletion is { } completed ? elapsed - completed : null);
    }

    private static string Duration(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    private static string Phase(IndexRecordingPhase phase) => phase switch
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
            IndexRecordingPhase.Completed => "Complete",
            IndexRecordingPhase.ExecutingTests => "Run tests",
            _ => phase.ToString(),
        };

    internal static string Render(IndexRecordingProgress state, TimeSpan elapsed, TimeSpan phaseElapsed, TimeSpan? sinceLastCompletion = null)
    {
        var phase = Phase(state.Phase);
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
