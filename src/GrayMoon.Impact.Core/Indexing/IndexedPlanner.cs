using System.Collections;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Fast path: Git plus the recorded inverted index. No project evaluation or weaving.</summary>
internal sealed class IndexedPlanner(IProcessGate gate)
{
    internal async Task<AnalysisResult?> TryAnalyzeAsync(AnalysisRequest request, CancellationToken token)
    {
        if (request.All || request.Solution is not null) return null;
        var git = await GitAdapter.OpenAsync(gate, request.Folder, token).ConfigureAwait(false);
        var index = IndexStore.Read(git.Root, request.Configuration ?? "Debug");
        if (index is null || index.Recordings.Length != index.Projects.Length ||
            !index.Recordings.Select(p => p.Project).ToHashSet(RepoPath.Comparer).SetEquals(index.Projects))
            return null;
        var changes = await git.ReadChangeSetAsync(request.Comparison, token).ConfigureAwait(false);
        if (changes.Comparison.Base != index.Commit) return null;
        var before = await git.ReadFingerprintAsync(changes, token).ConfigureAwait(false);
        var selection = Select(index, changes);
        if (selection is null) return null;
        var current = await git.ReadChangeSetAsync(request.Comparison, token).ConfigureAwait(false);
        if (current.Comparison != changes.Comparison || !current.Files.SequenceEqual(changes.Files) ||
            await git.ReadFingerprintAsync(current, token).ConfigureAwait(false) != before)
            throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed during index lookup.");
        return selection;
    }

    internal static AnalysisResult? Select(DependencyIndex index, ChangeSet changes)
    {
        // Additions/deletions and unsupported input changes invalidate historical evidence.
        // Unknown files also fall back rather than silently skipping tests.
        if (changes.Files.Any(f => f.IsSubmodule || f.Kind != ChangeKind.Modified ||
            Path.GetExtension(f.Path).ToLowerInvariant() is not (".cs" or ".js" or ".mjs" or ".cjs" or ".css" or ".html" or ".txt" or ".md")))
            return null;

        if (changes.Files.Any(file => !index.Recordings.Any(p => p.Lookup(file.Path).Any() || p.Sources.Contains(file.Path))))
            return null;
        var projects = index.Projects.Select(path => new Project(path, new HashSet<string>(), [], true, false)).ToArray();
        var planned = new List<Project>();
        var filters = new Dictionary<string, MethodSelection>(RepoPath.Comparer);
        var details = new List<ImpactWarning>();
        foreach (var project in projects)
        {
            var recorded = index.Recordings.Single(p => RepoPath.Comparer.Equals(p.Project, project.Path));
            if (changes.Files.Count == 0) continue;
            // Union compressed integer postings in one bitset, resolving names
            // only for selected methods. Lookups visit exact and ancestor paths.
            var selected = new BitArray(recorded.TestCount);
            var observed = new BitArray(recorded.TestCount);
            foreach (var file in changes.Files)
            {
                var managed = Path.GetExtension(file.Path).Equals(".cs", StringComparison.OrdinalIgnoreCase);
                var postings = recorded.Lookup(file.Path).ToArray();
                foreach (var posting in postings) posting.UnionInto(observed);
                if (managed)
                {
                    // Historical managed-code evidence is limited to the
                    // recorded compilation closure. Resource-only consumers are
                    // already selected by their observed postings; those reads do
                    // not imply all opaque managed calls can reach this assembly.
                    if (recorded.Sources.Contains(file.Path))
                        recorded.Uncertain.UnionInto(selected);
                }
                else
                {
                    recorded.Uncertain.UnionInto(selected);
                    recorded.ResourceUncertain.UnionInto(selected);
                }
            }
            static int Count(BitArray bits)
            {
                var count = 0;
                foreach (bool value in bits) if (value) count++;
                return count;
            }
            var observedCount = Count(observed);
            var uncertainCount = Count(selected);
            selected.Or(observed);
            var selectedCount = Count(selected);
            details.Add(new ImpactWarning("recorded-selection-detail", project.Path,
                $"Observed: {observedCount}; uncertain candidates: {uncertainCount}; union: {selectedCount}/{recorded.TestCount}; " +
                $"uncertainty-only: {selectedCount - observedCount}; execution: {(selectedCount == 0 ? "excluded" : selectedCount == recorded.TestCount ? "whole project" : "candidate method filter")}."));
            if (selectedCount == 0) continue;
            planned.Add(project);
            if (selectedCount == recorded.TestCount) continue;
            var theory = new BitArray(recorded.TestCount);
            recorded.Theories.UnionInto(theory);
            var methods = new Dictionary<string, int>(Math.Min(selectedCount, 256), StringComparer.Ordinal);
            var filtersText = new System.Text.StringBuilder();
            for (var id = 0; id < recorded.TestCount; id++)
            {
                if (!selected[id]) continue;
                var name = recorded.Names[id];
                var count = recorded.Counts[id];
                if (filtersText.Length != 0) filtersText.Append('|');
                filtersText.Append("FullyQualifiedName").Append(count > 1 || theory[id] ? '~' : '=').Append(name);
                methods.Add(name, count);
            }
            var filter = filtersText.ToString();
            if (filter.Length > 15000)
                details.Add(new ImpactWarning("recorded-filter-file", project.Path, "Large method filter will be supplied through a VSTest settings file."));
            filters.Add(project.Path, new MethodSelection(filter, methods, recorded.TestCount) { RequiresBuild = true });
        }
        var paths = planned.Select(p => p.Path).ToArray();
        var files = changes.Files.Select(file => new FileDecision(file, paths.Length > 0 ? FileEffect.Tests : FileEffect.NoTests,
            [], paths)).ToArray();
        var plan = new TestPlan(false, [], planned, files) { MethodSelections = filters };
        var warnings = new List<ImpactWarning> { new ImpactWarning("experimental-recorded-index", "",
            "Historical runtime evidence is provisional; C# selection uses recorded compilation ownership and observed reads. Newly reachable branches, changed DI wiring, external processes and unobserved resources may require wider execution. Run the full suite before merging.") };
        warnings.AddRange(details);
        return new AnalysisResult(index.Root, changes, new ProjectGraph(projects, [], []), plan, warnings);
    }
}
