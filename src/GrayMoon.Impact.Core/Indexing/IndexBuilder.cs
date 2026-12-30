using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Xml.Linq;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Indexing;

public sealed record IndexBuildResult(string Path, int Projects, int Recorded, int Tests, IReadOnlyList<string> Warnings);

/// <summary>Record a clean committed checkout. One full test execution per eligible project.</summary>
public sealed class IndexBuilder(IProcessGate gate)
{
    public async Task<IndexBuildResult> BuildAsync(string folder, string configuration, Action<string>? progress,
        CancellationToken token, Action<IndexRecordingProgress>? observe = null)
    {
        var totalClock = Stopwatch.StartNew();
        observe?.Invoke(new(IndexRecordingPhase.Discovering));
        if (!configuration.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
            throw new ImpactException(ImpactExitCode.CommandLine, "Unsupported configuration name.");
        var git = await GitAdapter.OpenAsync(gate, folder, token).ConfigureAwait(false);
        var before = await git.ReadChangeSetAsync(new ComparisonRequest(), token).ConfigureAwait(false);
        if (before.Files.Count != 0)
            throw new ImpactException(ImpactExitCode.Prerequisite, "Indexing requires a clean committed checkout. Commit or stash changes first.");
        var fingerprint = await git.ReadFingerprintAsync(before, token).ConfigureAwait(false);
        var analysis = await new ImpactAnalyzer(gate).AnalyzeAsync(new AnalysisRequest(git.Root)
        {
            All = true, AllowChanges = true, Configuration = configuration,
        }, token).ConfigureAwait(false);
        var graph = analysis.Projects!;
        var projects = graph.Projects.Where(p => p.IsTestProject).ToArray();
        var warnings = new List<string>();
        var recordings = new List<RecordedProject>();
        var recorder = Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll");
        if (!File.Exists(recorder))
            throw new ImpactException(ImpactExitCode.Prerequisite, "Managed recording component is missing: " + recorder);
        var recordedMethods = 0;
        for (var number = 0; number < projects.Length; number++)
        {
            var project = projects[number];
            var state = new IndexRecordingProgress(IndexRecordingPhase.Building)
            {
                Project = project.Path, ProjectNumber = number + 1, ProjectCount = projects.Length,
                RecordedProjects = recordings.Count, FailedProjects = warnings.Count, RecordedMethods = recordedMethods,
            };
            token.ThrowIfCancellationRequested();
            progress?.Invoke("Recording " + project.Path);
            try
            {
                observe?.Invoke(state);
                if (project.UsesMtp || project.TestFrameworkCount != 1)
                    throw new InvalidDataException("Only single-target xUnit/VSTest is supported.");
                var closure = Closure(project, graph);
                var recorded = await RecordAsync(git.Root, configuration, project, closure, recorder, progress,
                    token, state, observe).ConfigureAwait(false);
                recordings.Add(recorded);
                recordedMethods += recorded.TestCount;
                observe?.Invoke(state with
                {
                    Phase = IndexRecordingPhase.ProjectCompleted, RecordedProjects = recordings.Count,
                    RecordedMethods = recordedMethods, Detail = $"{recorded.TestCount:N0} test methods recorded",
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add(project.Path + ": " + ex.Message);
                progress?.Invoke(warnings[^1]);
                observe?.Invoke(state with { Phase = IndexRecordingPhase.ProjectFailed, FailedProjects = warnings.Count });
            }
        }
        var final = new IndexRecordingProgress(IndexRecordingPhase.Validating)
        {
            ProjectCount = projects.Length, RecordedProjects = recordings.Count,
            FailedProjects = warnings.Count, RecordedMethods = recordedMethods,
        };
        observe?.Invoke(final);
        var after = await git.ReadChangeSetAsync(new ComparisonRequest(), token).ConfigureAwait(false);
        if (after.Comparison != before.Comparison || after.Files.Count != 0 ||
            await git.ReadFingerprintAsync(after, token).ConfigureAwait(false) != fingerprint)
            throw new ImpactException(ImpactExitCode.Analysis, "Repository inputs changed during recording; index was not updated.");
        if (recordings.Count == 0)
            throw new ImpactException(ImpactExitCode.Analysis, "No complete project recordings; index was not updated. " + string.Join("\n", warnings));
        var index = new DependencyIndex(IndexStore.Version, git.Root, before.Comparison.Head, configuration,
            projects.Select(p => p.Path).ToArray(), recordings.ToArray());
        observe?.Invoke(final with { Phase = IndexRecordingPhase.WritingIndex });
        IndexStore.Write(index);
        observe?.Invoke(final with { Phase = IndexRecordingPhase.Completed });
        progress?.Invoke($"Recording finished: {recordings.Count}/{projects.Length} projects, " +
            $"{recordedMethods:N0} test methods; elapsed {RecordingDuration.Format(totalClock.ElapsedMilliseconds)}.");
        progress?.Invoke($"Compact index: {new FileInfo(IndexStore.Location(git.Root, configuration)).Length:N0} bytes; " +
            $"{recordings.Sum(p => p.PostingBytes):N0} posting payload bytes.");
        return new IndexBuildResult(IndexStore.Location(git.Root, configuration), projects.Length,
            recordings.Count, recordings.Sum(p => p.TestCount), warnings);
    }

    private static IReadOnlyList<Project> Closure(Project project, ProjectGraph graph)
    {
        var map = graph.Projects.ToDictionary(p => p.Path, RepoPath.Comparer);
        var seen = new HashSet<string>(RepoPath.Comparer);
        var queue = new Queue<Project>([project]);
        var result = new List<Project>();
        while (queue.TryDequeue(out var next))
        {
            if (!seen.Add(next.Path)) continue;
            result.Add(next);
            foreach (var reference in next.References)
                queue.Enqueue(map.TryGetValue(reference, out var item) ? item :
                    throw new InvalidDataException("Unresolved project reference: " + reference));
        }
        return result;
    }

    private async Task<RecordedProject> RecordAsync(string root, string configuration, Project project,
        IReadOnlyList<Project> closure, string recorder, Action<string>? progress, CancellationToken token,
        IndexRecordingProgress state, Action<IndexRecordingProgress>? observe)
    {
        var clock = Stopwatch.StartNew();
        var result = await gate.RunAsync(DotnetCommand.Create(root, null, "build", RepoPath.ToFull(root, project.Path),
            "--configuration", configuration, "--no-incremental", "--nologo"), token).ConfigureAwait(false);
        if (!result.Succeeded) throw new InvalidDataException("Build failed: " + DotnetCommand.LastLines(result));
        var buildMs = clock.ElapsedMilliseconds;
        observe?.Invoke(state with { Phase = IndexRecordingPhase.EvaluatingOutputs });
        var outputs = new List<string>();
        foreach (var item in closure)
        {
            var query = await gate.RunAsync(DotnetCommand.Create(root, TimeSpan.FromMinutes(2),
                "msbuild", RepoPath.ToFull(root, item.Path), "-nologo", "-property:Configuration=" + configuration,
                "-getProperty:TargetPath,TargetFramework,TargetFrameworks"), token).ConfigureAwait(false);
            if (!query.Succeeded) throw new InvalidDataException("Cannot evaluate target path: " + item.Path);
            using var json = JsonDocument.Parse(query.Output);
            var properties = json.RootElement.GetProperty("Properties");
            var path = properties.GetProperty("TargetPath").GetString();
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || RepoPath.FromFull(root, path) is null ||
                !File.Exists(path) || !string.IsNullOrEmpty(properties.GetProperty("TargetFrameworks").GetString()) ||
                properties.GetProperty("TargetFramework").GetString() != "net10.0")
                throw new InvalidDataException("Only single-target net10.0 recording outputs are supported: " + item.Path);
            outputs.Add(path);
        }
        var output = Path.GetDirectoryName(outputs[0])!;
        // A sibling output retains the same distance to the checkout root, including
        // for tests that locate resources relative to AppContext.BaseDirectory.
        var staging = Path.Combine(Path.GetDirectoryName(output)!, ".gm-impact-record-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            observe?.Invoke(state with { Phase = IndexRecordingPhase.CopyingOutputs });
            CopyTree(output, staging, token);
            var runtime = Path.Combine(staging, Path.GetFileName(recorder));
            if (File.Exists(runtime)) throw new InvalidDataException("Recording component name conflicts with the target.");
            File.Copy(recorder, runtime);
            AddRuntimeDependency(Path.ChangeExtension(Path.Combine(staging, Path.GetFileName(outputs[0])), ".deps.json"), runtime);
            var weaver = new RecordingWeaver(root, runtime);
            var names = new HashSet<string>(RepoPath.Comparer);
            var woven = 0;
            foreach (var path in outputs)
            {
                var name = Path.GetFileName(path);
                observe?.Invoke(state with { Phase = IndexRecordingPhase.Weaving,
                    Detail = $"Assembly {++woven}/{outputs.Count}: {name}" });
                var copy = Path.Combine(staging, name);
                if (!names.Add(name) || !File.Exists(copy) ||
                    GrayMoon.Impact.Core.Selection.FineGrained.AssemblyImpact.FileHash(copy) !=
                    GrayMoon.Impact.Core.Selection.FineGrained.AssemblyImpact.FileHash(path))
                    throw new InvalidDataException("Missing or ambiguous project output: " + name);
                weaver.Weave(copy, RepoPath.Comparer.Equals(path, outputs[0]));
            }

            var preparationMs = clock.ElapsedMilliseconds - buildMs;
            var settings = Path.Combine(staging, "impact.runsettings");
            var collector = new XElement("InProcDataCollector",
                new XAttribute("friendlyName", "GrayMoon Impact"),
                new XAttribute("enabled", "True"),
                new XAttribute("codebase", runtime),
                new XAttribute("assemblyQualifiedName", "GrayMoon.Impact.Recorder.ImpactCollector, " + AssemblyName.GetAssemblyName(runtime).FullName));
            new XDocument(new XElement("RunSettings",
                new XElement("RunConfiguration", new XElement("MaxCpuCount", 1), new XElement("DisableParallelization", true)),
                new XElement("xUnit", new XElement("ParallelizeTestCollections", false), new XElement("ParallelizeAssembly", false)),
                new XElement("InProcDataCollectionRunSettings", new XElement("InProcDataCollectors", collector)))).Save(settings);
            var record = Path.Combine(staging, "impact-record.txt");
            var request = DotnetCommand.Create(root, null, "vstest", Path.Combine(staging, Path.GetFileName(outputs[0])),
                "/Settings:" + settings, "/TestAdapterPath:" + staging, "/ResultsDirectory:" + staging,
                "/Logger:trx;LogFileName=impact-record.trx");
            var progressPath = Path.Combine(staging, "impact-progress.txt");
            var environment = new Dictionary<string, string?>(request.Environment)
            {
                ["GRAYMOON_IMPACT_RECORDING"] = record,
                ["GRAYMOON_IMPACT_RECORDING_PROGRESS"] = observe is null ? null : progressPath,
            };
            var executionStart = clock.ElapsedMilliseconds;
            var testState = state with { Phase = IndexRecordingPhase.RecordingTests };
            observe?.Invoke(testState);
            var execution = gate.RunAsync(request with { Environment = environment, OutputLimit = 16 * 1024 * 1024 }, token);
            if (observe is not null)
            {
                (int Started, int Completed)? last = null;
                void Update()
                {
                    var snapshot = RecordingProgressReader.Read(progressPath);
                    if (snapshot is not { } counts || snapshot == last) return;
                    if (last is { } previous && (counts.Started < previous.Started || counts.Completed < previous.Completed)) return;
                    last = counts;
                    observe(testState with { CasesStarted = counts.Started, CasesCompleted = counts.Completed });
                }
                while (await Task.WhenAny(execution, Task.Delay(1000, CancellationToken.None)).ConfigureAwait(false) != execution)
                    Update();
                Update();
            }
            var run = await execution.ConfigureAwait(false);
            var executionMs = clock.ElapsedMilliseconds - executionStart;
            var reconcileStart = clock.ElapsedMilliseconds;
            observe?.Invoke(state with { Phase = IndexRecordingPhase.Reconciling });
            try
            {
                if (!run.Succeeded) throw new InvalidDataException("Instrumented tests failed: " + DotnetCommand.LastLines(run, 40));
                RecordedProject recorded;
                var diagnostics = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_DIAGNOSTICS"));
                var tracePath = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_TRACE_PATH");
                using (var provenance = diagnostics ? new StreamWriter(Path.Combine(staging, "uncertainty.tsv")) : null)
                using (var trace = diagnostics && !string.IsNullOrWhiteSpace(tracePath)
                    ? new StreamWriter(Path.Combine(staging, "dependency.tsv")) : null)
                    recorded = RecordingReader.Read(project.Path, record, Path.Combine(staging, "impact-record.trx"), root, weaver.Sites, provenance, trace, tracePath);
                // Keep a concise success report for diagnosing precision regressions.
                SaveDiagnostics(staging, project.Path, weaver.Sites,
                    $"Methods: {recorded.TestCount}; managed uncertain: {recorded.UncertainCount}; resource uncertain: {recorded.ResourceUncertainCount}", success: true);
                var totalMs = clock.ElapsedMilliseconds;
                progress?.Invoke($"Recording timing {project.Path}: " +
                    $"build={RecordingDuration.Format(buildMs)}, preparation/weave={RecordingDuration.Format(preparationMs)}, " +
                    $"tests={RecordingDuration.Format(executionMs)}, reconciliation={RecordingDuration.Format(totalMs - reconcileStart)}, " +
                    $"total={RecordingDuration.Format(totalMs)}.");
                return recorded;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SaveDiagnostics(staging, project.Path, weaver.Sites, ex.Message);
                throw new InvalidDataException(ex.Message + "\n" + DotnetCommand.LastLines(run, 40), ex);
            }
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new InvalidDataException("Cannot remove recording output: " + staging, ex); }
        }
    }

    // Opt in only: raw evidence can contain local file paths and test output.
    private static void SaveDiagnostics(string staging, string project, IReadOnlyList<RecordingWeaver.Site> sites, string error, bool success = false)
    {
        var destination = Environment.GetEnvironmentVariable("GRAYMOON_IMPACT_DIAGNOSTICS");
        if (string.IsNullOrWhiteSpace(destination)) return;
        try
        {
            var folder = Path.Combine(Path.GetFullPath(destination), Path.GetFileNameWithoutExtension(project) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            foreach (var name in success ? new[] { "impact-record.trx", "uncertainty.tsv", "dependency.tsv" } : new[] { "impact-record.txt", "impact-record.trx", "uncertainty.tsv", "dependency.tsv" })
                if (File.Exists(Path.Combine(staging, name)))
                    File.Copy(Path.Combine(staging, name), Path.Combine(folder, name));
            File.WriteAllText(Path.Combine(folder, "summary.txt"), error);
            if (success) return;
            using var writer = new StreamWriter(Path.Combine(folder, "probe-map.tsv"));
            static string Encode(string value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
            for (var id = 0; id < sites.Count; id++)
                writer.WriteLine($"{id}\t{Encode(sites[id].Test ?? "")}\t{sites[id].IsTheory}\t{string.Join(',', sites[id].Sources.Select(Encode))}\t{Encode(sites[id].Caller ?? "")}\t{Encode(sites[id].Operation ?? "")}\t{sites[id].Mapping}");
            File.WriteAllText(Path.Combine(folder, "error.txt"), error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Diagnostics must never replace the actual recording failure.
        }
    }

    // A subprocess launched from the woven test assembly does not inherit the
    // testhost's collector load context. Give the private deps manifest an
    // explicit runtime asset so ordinary assembly resolution also succeeds.
    private static void AddRuntimeDependency(string manifest, string runtime)
    {
        var json = JsonNode.Parse(File.ReadAllText(manifest))?.AsObject()
            ?? throw new InvalidDataException("Missing test dependency manifest.");
        var identity = AssemblyName.GetAssemblyName(runtime);
        var version = identity.Version!.ToString();
        var key = identity.Name + "/" + version;
        var targetName = json["runtimeTarget"]?["name"]?.GetValue<string>()
            ?? throw new InvalidDataException("Missing runtime target.");
        var target = json["targets"]?[targetName]?.AsObject()
            ?? throw new InvalidDataException("Missing dependency target.");
        var libraries = json["libraries"]?.AsObject()
            ?? throw new InvalidDataException("Missing dependency libraries.");
        if (target.ContainsKey(key) || libraries.ContainsKey(key))
            throw new InvalidDataException("Recorder dependency identity already exists.");
        target.Add(key, new JsonObject
        {
            ["runtime"] = new JsonObject
            {
                [Path.GetFileName(runtime)] = new JsonObject { ["assemblyVersion"] = version },
            },
        });
        libraries.Add(key, new JsonObject { ["type"] = "project", ["serviceable"] = false, ["sha512"] = "" });
        File.WriteAllText(manifest, json.ToJsonString());
    }

    private static void CopyTree(string source, string target, CancellationToken token)
    {
        foreach (var file in Directory.EnumerateFiles(source))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Symbolic links in test output are not supported.");
            var destination = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, destination);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(destination, File.GetUnixFileMode(file));
        }
        foreach (var folder in Directory.EnumerateDirectories(source))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Symbolic links in test output are not supported.");
            var child = Path.Combine(target, Path.GetFileName(folder));
            Directory.CreateDirectory(child);
            CopyTree(folder, child, token);
        }
    }
}
