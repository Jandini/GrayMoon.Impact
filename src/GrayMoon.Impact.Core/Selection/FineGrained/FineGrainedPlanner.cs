using System.Text.Json;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Selection.FineGrained;

/// <summary>Experimental single-framework, body-only selector. All other changes retain the coarse plan.</summary>
internal sealed class FineGrainedPlanner(IProcessGate gate)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    public async Task<AnalysisResult> RefineAsync(AnalysisResult analysis, AnalysisRequest request, CancellationToken token)
    {
        var warnings = analysis.Warnings.ToList();
        var filters = new Dictionary<string, MethodSelection>(RepoPath.Comparer);
        AnalysisResult Finish() => analysis with
        {
            Warnings = warnings,
            Plan = analysis.Plan with { MethodSelections = filters },
        };

        void Warn(string path, string message) => warnings.Add(new ImpactWarning("experimental-test-selection", path, message));
        if (analysis.Changes is not { } changes || analysis.Plan.IsFullSuite || analysis.Projects is null ||
            analysis.Plan.Projects.Count == 0)
        {
            Warn("", "Retaining whole-project selection: the comparison is not eligible for method refinement.");
            return Finish();
        }

        // Only existing source and supported text resource edits are eligible.
        var resourceChange = changes.Files.Any(file => IsResource(file.Path));
        if (changes.Files.Any(file => file.Kind != ChangeKind.Modified ||
            !file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsResource(file.Path)))
        {
            Warn("", "Retaining whole-project selection: non-C# or structural file change.");
            return Finish();
        }
        if (analysis.Warnings.Any(w => w.Code is WarningCodes.ReferenceOutsideRepository or WarningCodes.ReferenceNotFound))
        {
            Warn("", "Retaining whole-project selection: incomplete project references.");
            return Finish();
        }

        var cache = new SnapshotCache(analysis.Root);
        var git = await GitAdapter.OpenAsync(gate, analysis.Root, token).ConfigureAwait(false);
        var fingerprint = await git.ReadFingerprintAsync(changes, token).ConfigureAwait(false);
        var temp = Directory.CreateTempSubdirectory("gm-impact-base-");
        var baseline = Path.Combine(temp.FullName, "tree");
        try
        {
            var added = await git.CreateBaselineAsync(baseline, changes.Comparison.Base, token).ConfigureAwait(false);
            if (!added.Succeeded)
            {
                Warn("", "Baseline checkout failed; retaining whole-project selection. " + DotnetCommand.LastLines(added));
                return Finish();
            }

            foreach (var project in analysis.Plan.Projects)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (project.UsesMtp || project.TestFrameworkCount != 1)
                        throw new InvalidDataException("Only single-framework xUnit/VSTest projects are supported.");
                    var closure = Closure(project, analysis.Projects);
                    var before = await BuildAsync(baseline, project, closure, request.Configuration, token, incremental: true).ConfigureAwait(false);
                    var after = await BuildAsync(analysis.Root, project, closure, request.Configuration, token).ConfigureAwait(false);
                    if (before.Framework != after.Framework)
                        throw new InvalidDataException("Baseline and current target frameworks differ.");

                    var oldGraph = cache.Read(before.TestAssembly, before.Assemblies, token, out var baselineHit);
                    var newGraph = cache.Read(after.TestAssembly, after.Assemblies, token, out var currentHit);
                    if (AssemblyImpact.Incompatibility(oldGraph, newGraph) is { } difference)
                        throw new InvalidDataException(difference);
                    var selected = AssemblyImpact.Compare(oldGraph, newGraph, resourceChange);
                    if (selected is null)
                        throw new InvalidDataException("No comparable body-only change, or build metadata/resources differ.");
                    if (selected.Tests.Count == 0 || selected.Tests.Count == newGraph.Tests.Count)
                        throw new InvalidDataException("No useful nonempty subset could be established.");

                    // Discover using the real adapter. Fail open on unexpected names, inheritance,
                    // custom display names or localized/ambiguous output. Do not trust metadata alone.
                    var discovery = await DiscoverAsync(analysis.Root, project, request.Configuration, token).ConfigureAwait(false);
                    var selection = CreateFilter(newGraph, selected, discovery);
                    if (selection is null)
                        throw new InvalidDataException("Discovery did not reconcile with the graph, or the filter was not useful.");
                    filters.Add(project.Path, selection with
                    {
                        TestAssembly = after.TestAssembly,
                        Assemblies = after.Assemblies,
                        OutputFingerprint = SnapshotCache.Key(after.TestAssembly, after.Assemblies, token),
                    });
                    Warn(project.Path, $"Experimental selection: {selection.Methods.Count}/{selection.DiscoveredMethods} test methods, " +
                        $"{selected.ChangedMethods} changed IL bodies, {selected.WidenedMethods} dynamic-boundary seeds. " +
                        $"Graph cache: baseline {(baselineHit ? "hit" : "miss")}, current {(currentHit ? "hit" : "miss")}. " +
                        "Not a substitute for the full suite.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Warn(project.Path, "Retaining whole-project selection: " + ex.Message);
                }
            }

            var now = await git.ReadChangeSetAsync(request.Comparison, token).ConfigureAwait(false);
            if (now.Comparison != changes.Comparison || !now.Files.SequenceEqual(changes.Files) ||
                fingerprint != await git.ReadFingerprintAsync(now, token).ConfigureAwait(false))
                throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed during method selection.");
            return Finish();
        }
        finally
        {
            // Always remove the detached checkout, including after cancellation. Do not reset or
            // switch the developer's branch. Do not delete Git metadata by hand.
            try
            {
                if (Directory.Exists(baseline))
                {
                    var removed = await git.RemoveBaselineAsync(baseline, CancellationToken.None).ConfigureAwait(false);
                    if (!removed.Succeeded)
                        Warn("", "Temporary baseline checkout could not be removed: " + baseline);
                }
                if (!Directory.Exists(baseline)) temp.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Warn("", "Temporary baseline cleanup failed: " + ex.Message);
            }
        }
    }

    private static bool IsResource(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".js" or ".mjs" or ".cjs" or ".css" or ".json" or ".html" or ".txt";

    private static IReadOnlyList<Project> Closure(Project project, ProjectGraph graph)
    {
        var byPath = graph.Projects.ToDictionary(p => p.Path, RepoPath.Comparer);
        var seen = new HashSet<string>(RepoPath.Comparer);
        var queue = new Queue<Project>([project]);
        var result = new List<Project>();
        while (queue.TryDequeue(out var next))
        {
            if (!seen.Add(next.Path)) continue;
            result.Add(next);
            foreach (var reference in next.References)
                queue.Enqueue(byPath.TryGetValue(reference, out var target) ? target :
                    throw new InvalidDataException("Unresolved project reference: " + reference));
        }
        return result;
    }

    private sealed record Build(string TestAssembly, string Framework, IReadOnlyList<string> Assemblies);

    private async Task<Build> BuildAsync(string root, Project project, IReadOnlyList<Project> closure,
        string? configuration, CancellationToken token, bool incremental = false)
    {
        var projectPath = RepoPath.ToFull(root, project.Path);
        List<string> arguments = ["build", projectPath, "--nologo"];
        if (!incremental) arguments.Add("--no-incremental");
        if (configuration is not null) arguments.AddRange(["--configuration", configuration]);
        var build = await gate.RunAsync(DotnetCommand.Create(root, Limit, arguments), token).ConfigureAwait(false);
        if (!build.Succeeded)
            throw new InvalidDataException("Build for analysis failed: " + DotnetCommand.LastLines(build));

        var outputs = new List<(string Path, string Framework)>();
        foreach (var item in closure)
        {
            List<string> query = ["msbuild", RepoPath.ToFull(root, item.Path), "-nologo",
                "-getProperty:TargetPath,TargetFramework,TargetFrameworks"];
            if (configuration is not null)
            {
                if (!configuration.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
                    throw new InvalidDataException("Unsupported configuration name for experimental selection.");
                query.Add("-property:Configuration=" + configuration);
            }
            var response = await gate.RunAsync(DotnetCommand.Create(root, Limit, query), token).ConfigureAwait(false);
            if (!response.Succeeded) throw new InvalidDataException("TargetPath evaluation failed.");
            using var json = JsonDocument.Parse(response.Output);
            var properties = json.RootElement.GetProperty("Properties");
            var framework = properties.GetProperty("TargetFramework").GetString();
            var frameworks = properties.GetProperty("TargetFrameworks").GetString();
            var path = properties.GetProperty("TargetPath").GetString();
            if (string.IsNullOrWhiteSpace(framework) || !string.IsNullOrWhiteSpace(frameworks) ||
                string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
                RepoPath.FromFull(root, path) is null || !File.Exists(path))
                throw new InvalidDataException("Missing or ambiguous evaluated build output: " + item.Path);
            outputs.Add((path, framework));
        }
        var test = outputs[0];
        var folder = Path.GetDirectoryName(test.Path)!;
        var assemblies = new List<string>();
        var names = new HashSet<string>(RepoPath.Comparer);
        foreach (var output in outputs)
        {
            var name = Path.GetFileName(output.Path);
            if (!names.Add(name)) throw new InvalidDataException("Duplicate project assembly name.");
            var copy = Path.Combine(folder, name);
            if (!File.Exists(copy) || AssemblyImpact.FileHash(copy) != AssemblyImpact.FileHash(output.Path))
                throw new InvalidDataException("Missing or stale project assembly copy: " + name);
            assemblies.Add(copy);
        }
        return new Build(assemblies[0], test.Framework, assemblies);
    }

    private async Task<IReadOnlyList<string>> DiscoverAsync(string root, Project project, string? configuration, CancellationToken token)
    {
        List<string> args = ["test", RepoPath.ToFull(root, project.Path), "--nologo", "--no-build", "--no-restore", "--list-tests"];
        if (configuration is not null) args.AddRange(["--configuration", configuration]);
        var request = DotnetCommand.Create(root, Limit, args);
        var environment = new Dictionary<string, string?>(request.Environment)
        {
            ["DOTNET_CLI_UI_LANGUAGE"] = "en-US",
            ["VSLANG"] = "1033",
        };
        var result = await gate.RunAsync(request with { Environment = environment }, token).ConfigureAwait(false);
        if (!result.Succeeded) throw new InvalidDataException("Test discovery failed.");
        return ParseDiscovery(result.Output);
    }

    internal static IReadOnlyList<string> ParseDiscovery(string output)
    {
        var lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var header = Array.FindIndex(lines, line =>
            line.Trim().Equals("The following Tests are available:", StringComparison.OrdinalIgnoreCase));
        if (header < 0) throw new InvalidDataException("Unrecognized VSTest discovery output.");
        // Treat anything else following the header as a mismatch rather than ignoring a possible test.
        return lines.Skip(header + 1).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
    }

    internal static MethodSelection? CreateFilter(AssemblyImpact.Snapshot snapshot, AssemblyImpact.Selection selection,
        IReadOnlyList<string> discovered)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var display in discovered)
        {
            var name = display.Split('(', 2)[0].TrimEnd();
            if (!snapshot.Tests.ContainsKey(name)) return null;
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }
        if (counts.Count != snapshot.Tests.Count) return null;

        var methods = new Dictionary<string, int>(StringComparer.Ordinal);
        var clauses = new List<string>();
        foreach (var test in selection.Tests)
        {
            // Restrict grammar for the POC; exotic identities can run whole project.
            if (!test.Name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.')) return null;
            methods.Add(test.Name, counts[test.Name]);
            clauses.Add("FullyQualifiedName" + (test.Theory ? "~" : "=") + test.Name);
        }
        var filter = string.Join('|', clauses);
        // Avoid MSBuild/Windows command-line limits. More advanced compression can be added
        // only after verifying the adapter's semantics end to end.
        return filter.Length is > 0 and <= 15000
            ? new MethodSelection(filter, methods, counts.Count)
            : null;
    }
}
