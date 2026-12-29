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

        static bool Matches(string dependency, string path) =>
            RepoPath.Comparer.Equals(dependency, path) ||
            (path.Length > dependency.Length && path[dependency.Length] == '/' &&
                RepoPath.Comparer.Equals(path[..dependency.Length], dependency));

        if (changes.Files.Any(file => !index.Recordings.Any(p => p.Dependencies.Keys.Any(d => Matches(d, file.Path)))))
            return null;
        var projects = index.Projects.Select(path => new Project(path, new HashSet<string>(), [], true, false)).ToArray();
        var planned = new List<Project>();
        var filters = new Dictionary<string, MethodSelection>(RepoPath.Comparer);
        foreach (var project in projects)
        {
            var recorded = index.Recordings.Single(p => RepoPath.Comparer.Equals(p.Project, project.Path));
            if (changes.Files.Count == 0) continue;
            var selected = recorded.Dependencies.Where(d => changes.Files.Any(f => Matches(d.Key, f.Path)))
                .SelectMany(d => d.Value).Concat(recorded.Uncertain).ToHashSet(StringComparer.Ordinal);
            if (selected.Count == 0) continue;
            planned.Add(project);
            if (selected.Count == recorded.Tests.Count) continue;
            var methods = selected.Order(StringComparer.Ordinal).ToDictionary(name => name, name => recorded.Tests[name], StringComparer.Ordinal);
            // Exact name plus parameterized-name prefix. Avoid broad substring filters
            // matching a different method whose name merely starts with this method.
            var filter = string.Join('|', methods.Keys.Select(name => "(FullyQualifiedName=" + name + "|FullyQualifiedName~" + name + "(" + ")"));
            // VSTest filter parentheses are syntax, so use the established conservative
            // contains form for multiple rows instead of trying to escape the literal.
            filter = string.Join('|', methods.Keys.Select(name => "FullyQualifiedName" + (methods[name] > 1 ? "~" : "=") + name));
            if (filter.Length > 15000) continue;
            filters.Add(project.Path, new MethodSelection(filter, methods, recorded.Tests.Count) { RequiresBuild = true });
        }
        var paths = planned.Select(p => p.Path).ToArray();
        var files = changes.Files.Select(file => new FileDecision(file, paths.Length > 0 ? FileEffect.Tests : FileEffect.NoTests,
            [], paths)).ToArray();
        var plan = new TestPlan(false, [], planned, files) { MethodSelections = filters };
        var warnings = new[] { new ImpactWarning("experimental-recorded-index", "",
            "Historical runtime evidence is provisional; newly reachable branches, changed DI wiring and unobserved resources may require wider execution. Run the full suite before merging.") };
        return new AnalysisResult(index.Root, changes, new ProjectGraph(projects, [], []), plan, warnings);
    }
}
