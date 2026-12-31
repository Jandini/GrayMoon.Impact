using System.Diagnostics;
using System.Xml.Linq;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>A synchronous transaction spanning selection, one instrumented
/// execution per selected project, and atomic publication. Readers never
/// acquire a writer lease or write evidence.</summary>
internal sealed class DifferentialSession : IDisposable
{
    private readonly IProcessGate _gate;
    private readonly GitAdapter _git;
    private readonly IndexEnvironment _environment;
    private readonly IndexSnapshot _snapshot;
    private readonly DependencyIndex? _baseline;
    private readonly string _configuration;
    private readonly FileStream? _lease;
    private readonly bool _inherited;
    private readonly string? _localGeneration;
    private readonly Dictionary<string, RecordedProject> _updates = new(RepoPath.Comparer);
    private readonly List<string> _errors = [];
    private readonly ProjectGraph _graph;
    private readonly bool _full;
    private readonly bool _writable;
    internal AnalysisResult Analysis { get; private set; }

    private DifferentialSession(IProcessGate gate, GitAdapter git, IndexEnvironment environment, IndexSnapshot snapshot,
        DependencyIndex? baseline, string configuration, FileStream? lease, bool inherited, string? localGeneration,
        AnalysisResult analysis, ProjectGraph graph, bool full, bool writable)
    {
        _gate = gate; _git = git; _environment = environment; _snapshot = snapshot; _baseline = baseline;
        _configuration = configuration; _lease = lease; _inherited = inherited; _localGeneration = localGeneration;
        Analysis = analysis; _graph = graph; _full = full; _writable = writable;
    }

    internal static async Task<DifferentialSession?> OpenAsync(IProcessGate gate, ImpactRequest request, CancellationToken token)
    {
        // An explicit solution, commit-only head or merge-base is a
        // different comparison contract; do not advance a working-tree cursor.
        // Shadow and dry-run can read a generation but never publish it.
        if (!request.UseRecordedIndex || request.Analysis.Solution is not null ||
            request.Analysis.Comparison.Head is not null || request.Analysis.Comparison.MergeBase) return null;
        var writable = request.Mode == ImpactMode.Run;
        var configuration = request.Analysis.Configuration ?? "Debug";
        if (!configuration.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
            throw new ImpactException(ImpactExitCode.CommandLine, "Unsupported configuration name.");
        var git = await GitAdapter.OpenAsync(gate, request.Analysis.Folder, token).ConfigureAwait(false);
        FileStream? lease = null;
        try
        {
            if (writable) lease = IndexReuse.Lease(git.Root, configuration);
            var local = IndexStore.Read(git.Root, configuration);
            var localGeneration = local?.Generation?.Id;
            var environment = await IndexEnvironment.ReadAsync(gate, git, token).ConfigureAwait(false);
            var baseline = local is not null && IndexReuse.Complete(local) && environment.Matches(local.Generation) ? local : null;
            var explicitBase = request.Analysis.Comparison.Base is not null;
            var initial = await git.ReadChangeSetAsync(request.Analysis.Comparison, token).ConfigureAwait(false);
            var inherited = false;
            if (baseline is null)
            {
                baseline = IndexReuse.Read(git.Root, configuration,
                    explicitBase ? initial.Comparison.Base : initial.Comparison.Head, environment);
                inherited = baseline is not null;
            }
            if (!request.Analysis.All && (baseline is null || explicitBase && initial.Comparison.Base != baseline.Commit))
                return null;
            var anchor = request.Analysis.All ? initial.Comparison.Head : baseline?.Commit ?? initial.Comparison.Head;
            IndexSnapshot snapshot;
            try { snapshot = await IndexSnapshot.ReadAsync(git, anchor, token).ConfigureAwait(false); }
            catch (InvalidDataException) { return null; }
            catch (ImpactException ex) when (ex.ExitCode == ImpactExitCode.Prerequisite && !request.Analysis.All)
            { return null; }
            // When the anchor no longer exists after history rewriting, refuse
            // to guess which inputs were recorded. Explicit --all recovers.
            var delta = !request.Analysis.All && baseline?.Generation is { } generation ? snapshot.Delta(generation, explicitBase) : snapshot.Changes;
            var selection = !request.Analysis.All && baseline is not null
                ? IndexedPlanner.Select(baseline, delta) : null;

            // Read the real current project graph. In read-only analysis, no
            // restore is permitted. A failed/incomplete inventory cannot be
            // used to publish a generation.
            var inventory = await new ImpactAnalyzer(gate).AnalyzeAsync(new AnalysisRequest(git.Root)
            {
                All = true, AllowChanges = request.Analysis.AllowChanges, Configuration = configuration,
            }, token).ConfigureAwait(false);
            var graph = inventory.Projects!;
            var currentProjects = graph.Projects.Where(p => p.IsTestProject).ToArray();
            var testPaths = currentProjects.Select(p => p.Path).ToHashSet(RepoPath.Comparer);
            var testInputChanged = delta.Files.Any(f => currentProjects.Any(p =>
                p.Items.Contains(f.Path) || f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                (p.Folder.Length == 0 || f.Path.StartsWith(p.Folder + "/", RepoPath.Comparer.Equals("a", "A")
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))));
            var full = request.Analysis.All || selection is null || testInputChanged ||
                baseline is not null && !testPaths.SetEquals(baseline.Projects);
            if (graph.Warnings.Any(w => w.Code is WarningCodes.ReferenceOutsideRepository or WarningCodes.ReferenceNotFound))
                return null;
            if (currentProjects.Any(p => p.UsesMtp || p.TestFrameworkCount != 1)) return null;
            if (!full && delta.Files.Count > 0 && selection!.Plan.Projects.Count == 0)
                full = true; // Newly reachable code cannot be ruled out by an empty historical observation.
            if (full)
                selection = inventory with
                {
                    Changes = request.Analysis.All || delta.Files.Count == 0 ? null : delta,
                    Plan = inventory.Plan with { Files = delta.Files.Select(f => new FileDecision(f, FileEffect.FullSuite,
                        [], currentProjects.Select(p => p.Path).ToArray(), "differential-refresh")).ToArray() },
                    Warnings = [.. inventory.Warnings, new ImpactWarning("differential-full-refresh", "",
                        "Structural, test-definition, project-inventory or unsupported input change: record the full current suite once.")],
                };
            else
            {
                var planned = selection!.Plan.Projects.Select(p => p.Path).ToHashSet(RepoPath.Comparer);
                // Managed changes with no historical consumer in an owning
                // project still require a complete recording of that project.
                var unobservedOwners = baseline!.Recordings.Where(p => !planned.Contains(p.Project) &&
                    delta.Files.Any(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && p.Sources.Contains(f.Path)))
                    .Select(p => p.Project).ToArray();
                planned.UnionWith(unobservedOwners);
                selection = selection with
                {
                    Projects = graph,
                    Plan = selection.Plan with { Projects = currentProjects.Where(p => planned.Contains(p.Path)).ToArray() },
                    Warnings = [.. selection.Warnings, .. unobservedOwners.Select(path => new ImpactWarning(
                        "differential-unobserved-owner", path, "Changed compiled source has no observed consumers; recording the full owning test project."))],
                };
            }
            var warning = inherited
                ? "Using a compatible clean baseline from a sibling worktree; no full bootstrap required."
                : baseline is null ? "Recording a new baseline." : "Using recorded generation " + baseline.Generation!.Id + ".";
            var analysis = selection! with
            {
                Warnings = [.. selection!.Warnings, new ImpactWarning("differential-generation", "", warning)],
            };
            var session = new DifferentialSession(gate, git, environment, snapshot, baseline, configuration,
                lease, inherited, localGeneration, analysis, graph, full, writable);
            lease = null;
            return session;
        }
        finally { lease?.Dispose(); }
    }

    internal async Task VerifyAsync(CancellationToken token)
    {
        var now = await IndexSnapshot.ReadAsync(_git, _snapshot.Changes.Comparison.Base, token).ConfigureAwait(false);
        if (!_snapshot.Same(now))
            throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed during differential execution; previous index retained.");
    }

    internal async Task<ProjectRun> RunAsync(Project project, TimeSpan? timeout, MethodSelection? filter, CancellationToken token, Action<IndexRecordingProgress>? observe = null)
    {
        if (!_writable) throw new InvalidOperationException("Read-only index transaction.");
        var clock = Stopwatch.StartNew();
        var state = new IndexRecordingProgress(IndexRecordingPhase.Building) { Project = project.Path };
        observe?.Invoke(state);
        IndexBuilder.PreparedRecording? prepared = null;
        try
        {
            var recorder = Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll");
            prepared = await new IndexBuilder(_gate).PrepareAsync(_git.Root, _configuration, project,
                IndexBuilder.Closure(project, _graph), recorder, token,
                state, observe, timeout ?? TimeSpan.FromHours(2)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _errors.Add(project.Path + ": " + ex.Message);
            // Preparation can reject unsupported recording without a test run.
            // Preserve ordinary test execution rather than losing its outcome.
            if (ex.Message.StartsWith("Build failed:", StringComparison.Ordinal) || ex.Message.StartsWith("Build timed out", StringComparison.Ordinal))
                return new ProjectRun(project.Path, ProjectRunStatus.BuildFailed, null, null, [], ex.Message, clock.Elapsed, "");
            await VerifyAsync(token).ConfigureAwait(false);
            if (filter is not null)
            {
                var filters = new Dictionary<string, MethodSelection>(Analysis.Plan.MethodSelections, RepoPath.Comparer);
                filters.Remove(project.Path);
                Analysis = Analysis with { Plan = Analysis.Plan with { MethodSelections = filters },
                    Warnings = [.. Analysis.Warnings, new ImpactWarning("differential-structure-refresh", project.Path,
                        "Recording preparation could not establish structural compatibility; executing the full ordinary project without updating evidence.")] };
            }
            return await new TestRunner(_gate).RunAsync(_git.Root, project, _configuration, timeout, token).ConfigureAwait(false);
        }

        try
        {
            var old = _baseline?.Recordings.SingleOrDefault(p => RepoPath.Comparer.Equals(p.Project, project.Path));
            if (filter is not null)
            {
                var widened = StructureSelection.Widen(old, prepared.Weaver.Structure, filter);
                if (widened.Reason is { } reason)
                {
                    var filters = new Dictionary<string, MethodSelection>(Analysis.Plan.MethodSelections, RepoPath.Comparer);
                    if (widened.Filter is { } expanded) filters[project.Path] = expanded;
                    else filters.Remove(project.Path);
                    Analysis = Analysis with
                    {
                        Plan = Analysis.Plan with { MethodSelections = filters },
                        Warnings = [.. Analysis.Warnings, new ImpactWarning(widened.Filter is null
                            ? "differential-structure-refresh" : "differential-initializer-consumers", project.Path,
                            reason + (widened.Filter is null ? " Recording the full project once." : ""))],
                    };
                }
                filter = widened.Filter;
            }
            if (filter is not null)
            {
                var settings = XDocument.Load(prepared.Settings);
                settings.Root!.Element("RunConfiguration")!.Add(new XElement("TestCaseFilter", filter.Filter));
                settings.Save(prepared.Settings);
            }
            await VerifyAsync(token).ConfigureAwait(false);
            var recording = Path.Combine(prepared.Staging, "impact-record.txt");
            var trx = Path.Combine(prepared.Staging, "impact-record.trx");
            var request = DotnetCommand.Create(_git.Root, timeout ?? TimeSpan.FromHours(2), "vstest", prepared.Assembly,
                "/Settings:" + prepared.Settings, "/TestAdapterPath:" + prepared.Staging,
                "/ResultsDirectory:" + prepared.Staging, "/Logger:trx;LogFileName=impact-record.trx");
            var progressPath = Path.Combine(prepared.Staging, "impact-progress.txt");
            var testState = state with { Phase = IndexRecordingPhase.RecordingTests };
            observe?.Invoke(testState);
            var execution = _gate.RunAsync(request with
            {
                Environment = new Dictionary<string, string?>(request.Environment)
                {
                    ["GRAYMOON_IMPACT_RECORDING"] = recording,
                    ["GRAYMOON_IMPACT_RECORDING_PROGRESS"] = observe is null ? null : progressPath,
                    ["GRAYMOON_IMPACT_BENCHMARK_METRICS"] = null,
                    ["GRAYMOON_IMPACT_CASE_ALLOCATIONS"] = null,
                },
                OutputLimit = 16 * 1024 * 1024,
            }, token).ConfigureAwait(false);
            var result = await RecordingProgressReader.ObserveAsync(execution, progressPath, testState, observe).ConfigureAwait(false);
            observe?.Invoke(state with { Phase = IndexRecordingPhase.Reconciling });
            var run = TestRunner.Evaluate(project, result, prepared.Staging, request.Timeout, clock.Elapsed);
            TestRunner.PreserveResults(project, prepared.Staging);
            if (filter is not null) run = TestRunner.VerifySelection(run, filter);
            if (run.Status != ProjectRunStatus.Passed)
            {
                _errors.Add(project.Path + ": tests did not complete successfully.");
                return run;
            }
            try
            {
                var recorded = RecordingReader.Read(project.Path, recording, trx, _git.Root, prepared.Weaver.Sites,
                    structureSignature: prepared.Weaver.StructureSignature, initializers: prepared.Weaver.Structure.Initializers);
                if (filter is not null && filter.Methods.Any(p => !recorded.Names.Contains(p.Key, StringComparer.Ordinal)))
                    throw new InvalidDataException("Selected method identities are missing.");
                _updates.Add(project.Path, DifferentialMerger.Merge(old, recorded, filter is null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Test success and evidence success are independent. Never
                // execute the same tests again simply because evidence failed.
                _errors.Add(project.Path + ": " + ex.Message);
            }
            return run with { Duration = clock.Elapsed };
        }
        finally
        {
            try { IndexBuilder.DeleteStaging(prepared.Staging); }
            catch (InvalidDataException ex) { _errors.Add(project.Path + ": " + ex.Message); }
        }
    }

    internal async Task<ImpactWarning> PublishAsync(bool passed, CancellationToken token)
    {
        ImpactWarning Pending(string reason) => new("differential-index-pending", "", "Index not synchronized; previous generation retained. " + reason);
        if (!_writable) return Pending("Read-only transaction.");
        if (!passed || _errors.Count != 0)
            return Pending(_errors.Count == 0 ? "Tests did not pass." : string.Join("; ", _errors));
        if (Analysis.Plan.Projects.Any(p => !_updates.ContainsKey(p.Path)))
            return Pending("Incomplete selected project evidence.");
        if (Analysis.Changes is { Files.Count: > 0 } && _updates.Count == 0)
            return Pending("No observed consumers were executed; changed inputs remain pending.");
        try
        {
            await VerifyAsync(token).ConfigureAwait(false);
            if (await IndexEnvironment.ReadAsync(_gate, _git, token).ConfigureAwait(false) != _environment)
                return Pending("The recording environment changed.");
            var current = IndexStore.Read(_git.Root, _configuration);
            if (current?.Generation?.Id != _localGeneration)
                return Pending("A newer local index generation exists.");
            var paths = _graph.Projects.Where(p => p.IsTestProject).Select(p => p.Path).ToArray();
            var recordings = new List<RecordedProject>();
            foreach (var path in paths)
            {
                if (_updates.TryGetValue(path, out var updated)) recordings.Add(updated);
                else if (!_full && _baseline?.Recordings.SingleOrDefault(p => RepoPath.Comparer.Equals(p.Project, path)) is { } old)
                    recordings.Add(old);
                else return Pending("No complete evidence for " + path);
            }
            if (recordings.Count == 0) return Pending("No test projects.");
            var head = _snapshot.Changes.Comparison.Head;
            var anchor = _snapshot.Clean ? head : _snapshot.Changes.Comparison.Base;
            IndexInput[] inputs = _snapshot.Clean ? [] : _snapshot.Inputs;
            // Avoid rewriting an already-current local generation on an
            // unchanged run, but materialize an inherited clean generation.
            if (_updates.Count == 0 && !_inherited && _baseline?.Commit == anchor &&
                _baseline?.Generation is { } prior && prior.TestedHead == head && prior.Inputs.SequenceEqual(inputs))
                return new ImpactWarning("differential-index-current", "", "Index generation already matches the recorded inputs.");
            var index = new DependencyIndex(IndexStore.Version, _git.Root, anchor, _configuration, paths, recordings.ToArray())
            { Generation = IndexGeneration.Create(head, _environment, inputs) };
            await VerifyAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            IndexStore.Write(index);
            var cache = "";
            if (_snapshot.Clean)
                try { IndexReuse.Save(index, _environment); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { cache = " Reusable baseline cache was not saved: " + ex.Message; }
            var skipped = recordings.Sum(p => p.SkippedCounts.Sum());
            return new ImpactWarning("differential-index-synchronized", "",
                $"Published generation {index.Generation!.Id}; {_updates.Count} project(s) refreshed, " +
                $"{recordings.Count - _updates.Count} retained; {inputs.Length} changed input(s) relative to anchor. " +
                $"{skipped} skipped row(s) retain conservative evidence.{cache}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Pending(ex.Message);
        }
    }

    public void Dispose() => _lease?.Dispose();
}
