using System.Diagnostics;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection.FineGrained;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core;

/// <summary>Does "analyze" and "run" from the change to the outcome.</summary>
public sealed class ImpactPipeline(IProcessGate gate, IProgressObserver? observer = null)
{
    /// <exception cref="ImpactException">Only for exit code 2. Each other failure is in the report.</exception>
    public async Task<ImpactReport> ExecuteAsync(ImpactRequest request, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        AnalysisResult? analysis = null;
        List<ProjectRun>? runs = null;
        TimeSpan? analysisTime = null;
        DifferentialSession? differential = null;
        void IndexWarning(ImpactWarning warning)
        {
            if (analysis is not null) analysis = analysis with { Warnings = [.. analysis.Warnings, warning] };
        }

        ImpactReport Report(ImpactOutcome outcome, ImpactExitCode exitCode, string? error = null) => new(
            request,
            outcome,
            exitCode,
            analysis,
            runs,
            error,
            analysisTime ?? clock.Elapsed,
            runs is null ? null : clock.Elapsed - analysisTime);

        try
        {
            observer?.AnalysisStarted();
            if (request.UseRecordedIndex)
            {
                differential = await DifferentialSession.OpenAsync(gate, request, cancellationToken).ConfigureAwait(false);
                analysis = differential?.Analysis;
            }
            var indexed = analysis is not null;
            analysis ??= await new ImpactAnalyzer(gate).AnalyzeAsync(request.Analysis with { RequireInventory = request.Mode == ImpactMode.Shadow }, cancellationToken).ConfigureAwait(false);
            if (request.UseRecordedIndex && !indexed)
                analysis = analysis with { Warnings = [.. analysis.Warnings,
                    new ImpactWarning("recorded-index-fallback", "", "No compatible differential generation for this comparison; using ordinary project selection. Use gm-impact index or run --all --indexed to establish a baseline.")] };
            if (!indexed && request.ExperimentalTestSelection && request.Mode is ImpactMode.Run or ImpactMode.Shadow && !request.Analysis.All)
                analysis = await new FineGrainedPlanner(gate).RefineAsync(analysis, request.Analysis, cancellationToken).ConfigureAwait(false);
            analysisTime = clock.Elapsed;

            if (analysis.Changes is { Files.Count: 0 })
            {
                if (differential is null && request is { IsCi: true, Mode: not ImpactMode.Analyze, Analysis.Comparison.Base: null })
                    throw new ImpactException(ImpactExitCode.CommandLine, "The working tree has no change. In CI, 'run' needs --base or --all.");
                if (request.Mode != ImpactMode.Shadow)
                {
                    if (request.Mode == ImpactMode.Run && differential is not null)
                        IndexWarning(await differential.PublishAsync(true, cancellationToken).ConfigureAwait(false));
                    return Report(ImpactOutcome.NoChange, ImpactExitCode.Success);
                }
            }

            // A shadow run without a planned project is important: each failed test is then a missed test.
            var projects = request.Mode == ImpactMode.Shadow
                ? [.. analysis.Projects!.Projects.Where(project => project.IsTestProject).OrderBy(project => project.Path, StringComparer.Ordinal)]
                : analysis.Plan.Projects;
            if (projects.Count == 0)
            {
                if (request.Mode == ImpactMode.Run && differential is not null)
                    IndexWarning(await differential.PublishAsync(true, cancellationToken).ConfigureAwait(false));
                return Report(analysis.Plan.IsFullSuite || request.Mode == ImpactMode.Shadow ? ImpactOutcome.NoTestProjects : ImpactOutcome.NoAffectedTests, ImpactExitCode.Success);
            }
            if (request.Mode == ImpactMode.Analyze)
                return Report(ImpactOutcome.Planned, ImpactExitCode.Success);

            var notSupported = projects.Where(project => project.UsesMtp).Select(project => project.Path).ToList();
            if (notSupported.Count > 0)
                return Report(ImpactOutcome.PrerequisiteMissing, ImpactExitCode.Prerequisite, $"The tool does not support Microsoft.Testing.Platform (MTP), so it started no test. These projects use it: {string.Join(", ", notSupported)}");
            if (request.Mode == ImpactMode.DryRun)
                return Report(ImpactOutcome.Planned, ImpactExitCode.Success);

            // Recheck the comparison before and after filtered execution. Do not report a
            // successful selection if the developer edited the checkout during the run.
            GitAdapter? selectionGit = null;
            string? selectionFingerprint = null;
            if (differential is null && analysis.Plan.MethodSelections.Count > 0 && analysis.Changes is { } selectedChanges)
            {
                selectionGit = await GitAdapter.OpenAsync(gate, analysis.Root, cancellationToken).ConfigureAwait(false);
                selectionFingerprint = await selectionGit.ReadFingerprintAsync(selectedChanges, cancellationToken).ConfigureAwait(false);
            }

            async Task VerifySelectionInputsAsync()
            {
                if (differential is not null)
                {
                    await differential.VerifyAsync(cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (selectionGit is null || analysis.Changes is not { } expected) return;
                var current = await selectionGit.ReadChangeSetAsync(request.Analysis.Comparison, cancellationToken).ConfigureAwait(false);
                if (current.Comparison != expected.Comparison || !current.Files.SequenceEqual(expected.Files) ||
                    await selectionGit.ReadFingerprintAsync(current, cancellationToken).ConfigureAwait(false) != selectionFingerprint)
                    throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed during filtered execution.");
            }

            runs = [];
            var runner = new TestRunner(gate);
            for (var index = 0; index < projects.Count; index++)
            {
                observer?.ProjectStarted(projects[index].Path, index + 1, projects.Count);
                await VerifySelectionInputsAsync().ConfigureAwait(false);
                var filter = request.Mode == ImpactMode.Shadow ? null : analysis.Plan.MethodSelections.GetValueOrDefault(projects[index].Path);
                if (filter?.TestAssembly is { } assembly &&
                    SnapshotCache.Key(assembly, filter.Assemblies, cancellationToken) != filter.OutputFingerprint)
                    throw new ImpactException(ImpactExitCode.Analysis, "Build outputs changed after the method plan was prepared.");
                var run = differential is not null && request.Mode == ImpactMode.Run
                    ? await differential.RunAsync(projects[index], request.Timeout, filter, cancellationToken,
                        observer is null ? null : observer.RecordingProgress).ConfigureAwait(false)
                    : await runner.RunAsync(analysis.Root, projects[index], request.Analysis.Configuration, request.Timeout, cancellationToken, filter).ConfigureAwait(false);
                if (differential is not null && request.Mode == ImpactMode.Run) analysis = differential.Analysis;
                runs.Add(run);
                observer?.ProjectEnded(run);
                await VerifySelectionInputsAsync().ConfigureAwait(false);
            }

            if (differential is not null && request.Mode == ImpactMode.Run)
            {
                observer?.SynchronizationStarted();
                IndexWarning(await differential.PublishAsync(runs.All(run => run.Status == ProjectRunStatus.Passed), cancellationToken).ConfigureAwait(false));
            }
            return runs.Any(run => run.Status is not (ProjectRunStatus.Passed or ProjectRunStatus.TestsFailed)) ? Report(ImpactOutcome.BuildOrRunnerFailed, ImpactExitCode.BuildOrRunner)
                : runs.Any(run => run.Status == ProjectRunStatus.TestsFailed) ? Report(ImpactOutcome.TestsFailed, ImpactExitCode.TestFailed)
                : Report(ImpactOutcome.Passed, ImpactExitCode.Success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (differential is not null && request.Mode == ImpactMode.Run)
                IndexWarning(new ImpactWarning("differential-index-pending", "", "Index not synchronized; execution was cancelled."));
            return Report(ImpactOutcome.Cancelled, ImpactExitCode.Cancelled, "The command was cancelled.");
        }
        catch (ImpactException ex) when (ex.ExitCode != ImpactExitCode.CommandLine)
        {
            if (differential is not null && request.Mode == ImpactMode.Run)
                IndexWarning(new ImpactWarning("differential-index-pending", "", "Index not synchronized; previous generation retained."));
            var outcome = ex.ExitCode switch
            {
                ImpactExitCode.Prerequisite => ImpactOutcome.PrerequisiteMissing,
                ImpactExitCode.BuildOrRunner => ImpactOutcome.BuildOrRunnerFailed,
                _ => ImpactOutcome.AnalysisFailed,
            };
            return Report(outcome, ex.ExitCode, ex.Message);
        }
        catch (Exception ex) when (ex is not ImpactException)
        {
            if (differential is not null && request.Mode == ImpactMode.Run)
                IndexWarning(new ImpactWarning("differential-index-pending", "", "Index not synchronized; previous generation retained."));
            // An error in the tool itself must not look like a result. The complete text is necessary to correct it.
            return runs is null
                ? Report(ImpactOutcome.AnalysisFailed, ImpactExitCode.Analysis, $"Unexpected error: {ex}")
                : Report(ImpactOutcome.BuildOrRunnerFailed, ImpactExitCode.BuildOrRunner, $"Unexpected error: {ex}");
        }
        finally { differential?.Dispose(); }
    }
}
