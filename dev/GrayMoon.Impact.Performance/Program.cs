using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;

// Development-only experiment: never invokes IndexStore.Write or resumes checkpoints.
if (args.Length > 0 && args[0] == "structure")
{
    await StructureInvestigation.RunAsync(args[1..]);
    return;
}
if (args.Length > 0 && args[0] == "phase2")
{
    await Investigation.RunAsync(args[1..]);
    return;
}
if (args.Length != 6)
    throw new ArgumentException("Usage: performance <clean checkout> <project path> <evidence directory> <baseline recorder DLL> <no-op recorder DLL> <candidate recorder DLL>");
var root = Path.GetFullPath(args[0]);
var projectPath = args[1].Replace('\\', '/');
var evidence = Path.GetFullPath(args[2]);
var baselineRecorder = Path.GetFullPath(args[3]);
var noOp = Path.GetFullPath(args[4]);
var candidate = Path.GetFullPath(args[5]);
var recorder = Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll");
Directory.CreateDirectory(evidence);
var gate = new ProcessGate();
var token = CancellationToken.None;
var git = await GitAdapter.OpenAsync(gate, root, token);
root = git.Root;
var before = await git.ReadChangeSetAsync(new ComparisonRequest(), token);
if (before.Files.Count != 0) throw new InvalidOperationException("Benchmark requires a clean checkout.");
var fingerprint = await git.ReadFingerprintAsync(before, token);
var analysis = await new ImpactAnalyzer(gate).AnalyzeAsync(new AnalysisRequest(root)
{
    All = true, AllowChanges = true, Configuration = "Debug",
}, token);
var graph = analysis.Projects!;
var project = graph.Projects.Single(p => p.Path.Replace('\\', '/') == projectPath && p.IsTestProject);
if (project.UsesMtp || project.TestFrameworkCount != 1) throw new InvalidOperationException("Only single-target VSTest supported.");
var state = new IndexRecordingProgress(IndexRecordingPhase.Building) { Project = project.Path };
var prepared = await new IndexBuilder(gate).PrepareAsync(root, "Debug", project, IndexBuilder.Closure(project, graph),
    recorder, token, state, p => Console.WriteLine($"PREPARE {p.Phase} {p.Detail}"), TimeSpan.FromMinutes(10));
var snapshots = Path.Combine(evidence, "snapshots-" + Guid.NewGuid().ToString("N"));
var nativeSnapshot = Path.Combine(snapshots, "native");
var wovenSnapshot = Path.Combine(snapshots, "woven");
var results = new List<Measurement>();
var coverage = new Dictionary<string, string[]>(StringComparer.Ordinal);
var indexes = new Dictionary<string, RecordedProject>(StringComparer.Ordinal);
var settingsXml = File.ReadAllText(prepared.Settings);
var timeout = TimeSpan.FromMinutes(90);
try
{
    Directory.CreateDirectory(nativeSnapshot);
    Directory.CreateDirectory(wovenSnapshot);
    IndexBuilder.CopyTree(prepared.OriginalOutput, nativeSnapshot, token);
    IndexBuilder.CopyTree(prepared.Staging, wovenSnapshot, token);
    // Same runner, build, paths and runsettings. ABBA order for paired comparisons;
    // native/no-op are screening controls, not repeated estimates.
    foreach (var mode in new[] { "native", "baseline-1", "candidate-1", "noop", "candidate-2", "baseline-2" })
    {
        IndexBuilder.DeleteStaging(prepared.Staging);
        Directory.CreateDirectory(prepared.Staging);
        IndexBuilder.CopyTree(mode == "native" ? nativeSnapshot : wovenSnapshot, prepared.Staging, token);
        var settings = XDocument.Parse(settingsXml);
        if (mode == "native")
            settings.Root!.Element("InProcDataCollectionRunSettings")!.Remove();
        else
            File.Copy(mode == "noop" ? noOp : mode.StartsWith("candidate", StringComparison.Ordinal) ? candidate : baselineRecorder,
                Path.Combine(prepared.Staging, Path.GetFileName(recorder)), overwrite: true);
        settings.Save(prepared.Settings);
        var dir = Path.Combine(evidence, mode);
        Directory.CreateDirectory(dir);
        var record = Path.Combine(prepared.Staging, "impact-record.txt");
        var trx = Path.Combine(prepared.Staging, "impact-record.trx");
        Console.WriteLine($"START {mode} {project.Path}");
        var watch = Stopwatch.StartNew();
        var request = DotnetCommand.Create(root, timeout, "vstest", prepared.Assembly, "/Settings:" + prepared.Settings,
             "/TestAdapterPath:" + prepared.Staging, "/ResultsDirectory:" + prepared.Staging,
             "/Logger:trx;LogFileName=impact-record.trx");
        var execution = gate.RunAsync(request with
        {
            OutputLimit = 16 * 1024 * 1024,
            Environment = new Dictionary<string, string?>(request.Environment)
            {
                ["GRAYMOON_IMPACT_RECORDING"] = mode == "native" ? null : record,
                ["GRAYMOON_IMPACT_RECORDING_PROGRESS"] = null,
                ["GRAYMOON_IMPACT_BENCHMARK_METRICS"] = mode == "native" ? null : Path.Combine(dir, "host-metrics.json"),
            },
        }, token);
        while (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(30))) != execution)
            Console.WriteLine($"RUNNING {mode} {watch.Elapsed:c}");
        var result = await execution;
        watch.Stop();
        File.WriteAllText(Path.Combine(dir, "stdout.txt"), result.Output);
        File.WriteAllText(Path.Combine(dir, "stderr.txt"), result.Error);
        if (File.Exists(trx)) File.Copy(trx, Path.Combine(dir, "results.trx"));
        var rows = File.Exists(trx) ? ResultFile.Read(trx) : null;
        var valid = result.Succeeded && rows is not null && rows.RunnerErrors.Count == 0 && rows.Tests.Count > 0
            && rows.Tests.All(t => t.ClassName is not null && t.MethodName is not null && t.Status.ToString() != "Failed");
        var measurement = new Measurement(mode, watch.Elapsed.TotalSeconds, result.ExitCode, result.TimedOut,
            valid, rows?.Tests.Count ?? 0, rows?.Tests.Count(t => t.Status.ToString() == "Passed") ?? 0,
            rows?.Tests.Count(t => t.Status.ToString() == "Skipped") ?? 0, null, null);
        // Save the observed timing even if the subsequent identity/coverage gate fails.
        results.Add(measurement);
        SaveResults();
        Console.WriteLine("MEASUREMENT " + JsonSerializer.Serialize(measurement));
        if (!valid || rows is null) throw new InvalidDataException("Incomplete or failed execution: " + mode);
        if (mode != "native")
        {
            using var metrics = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "host-metrics.json")));
            measurement = measurement with { HostMetrics = metrics.RootElement.Clone() };
            results[^1] = measurement;
            SaveResults();
            Console.WriteLine("HOST METRICS " + mode + " " + metrics.RootElement.GetRawText());
        }
        coverage[mode] = rows.Tests.Select(t => JsonSerializer.Serialize(new { t.ClassName, t.MethodName, t.Name, t.Status }))
            .Order(StringComparer.Ordinal).ToArray();
        if (mode == "noop" && File.Exists(record)) throw new InvalidDataException("No-op unexpectedly emitted evidence.");
        if (mode.StartsWith("baseline", StringComparison.Ordinal) || mode.StartsWith("candidate", StringComparison.Ordinal))
        {
            var clock = Stopwatch.StartNew();
            var indexed = RecordingReader.Read(project.Path, record, trx, root, prepared.Weaver.Sites);
            clock.Stop();
            indexes.Add(mode, indexed);
            CompactIndexCodec.Write(Path.Combine(dir, "evidence.gmi"), new DependencyIndex(
                IndexStore.Version, root, before.Comparison.Head, "Debug", [project.Path], [indexed]));
            results[^1] = measurement with { Methods = indexed.TestCount, ReconciliationSeconds = clock.Elapsed.TotalSeconds };
            SaveResults();
        }
        var after = await git.ReadChangeSetAsync(new ComparisonRequest(), token);
        if (after.Comparison != before.Comparison || after.Files.Count != 0 ||
            await git.ReadFingerprintAsync(after, token) != fingerprint)
            throw new InvalidDataException("Tracked checkout changed during benchmark.");
    }

    var rowMatches = coverage.Values.All(rows => rows.SequenceEqual(coverage["baseline-1"], StringComparer.Ordinal));
    var reference = indexes["baseline-1"];
    var comparisons = indexes.Select(pair => new
    {
        mode = pair.Key,
        exact = SameEvidence(reference, pair.Value),
        addedDependencies = pair.Value.Dependencies.Keys.Except(reference.Dependencies.Keys, reference.Dependencies.Comparer).Count(),
        missingDependencies = reference.Dependencies.Keys.Except(pair.Value.Dependencies.Keys, reference.Dependencies.Comparer).Count(),
    }).ToArray();
    var exact = comparisons.All(c => c.exact);
    var baseline = results.Where(x => x.Mode.StartsWith("baseline", StringComparison.Ordinal)).Average(x => x.Seconds);
    var optimized = results.Where(x => x.Mode.StartsWith("candidate", StringComparison.Ordinal)).Average(x => x.Seconds);
    var pair1 = results.Single(x => x.Mode == "baseline-1").Seconds / results.Single(x => x.Mode == "candidate-1").Seconds;
    var pair2 = results.Single(x => x.Mode == "baseline-2").Seconds / results.Single(x => x.Mode == "candidate-2").Seconds;
    var report = new
    {
        project = project.Path, commit = before.Comparison.Head, processors = Environment.ProcessorCount,
        buildSeconds = prepared.BuildMs / 1000.0, preparationSeconds = prepared.PreparationMs / 1000.0,
        rowMatches, exactEvidence = exact, comparisons, baselineSeconds = baseline, candidateSeconds = optimized,
        candidateSpeedup = rowMatches && exact ? baseline / optimized : (double?)null,
        candidateTimeReduction = rowMatches && exact ? 1 - optimized / baseline : (double?)null,
        pair1Speedup = rowMatches && exact ? pair1 : (double?)null,
        pair2Speedup = rowMatches && exact ? pair2 : (double?)null,
        significant = rowMatches && exact && pair1 >= 1 / 0.9 && pair2 >= 1 / 0.9,
        measurements = results,
    };
    var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText(Path.Combine(evidence, "comparison.json"), json);
    Console.WriteLine("PERFORMANCE COMPARISON " + JsonSerializer.Serialize(report));
    if (!rowMatches || !exact)
        Console.WriteLine("EQUIVALENCE NOT ESTABLISHED: no candidate performance claim.");
}
finally
{
    IndexBuilder.DeleteStaging(prepared.Staging);
    IndexBuilder.DeleteStaging(snapshots);
}

void SaveResults() => File.WriteAllText(Path.Combine(evidence, "measurements.json"),
    JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));

static bool SameEvidence(RecordedProject a, RecordedProject b)
{
    if (!a.Names.SequenceEqual(b.Names) || !a.Counts.SequenceEqual(b.Counts) ||
        !a.Sources.SetEquals(b.Sources) || a.Dependencies.Count != b.Dependencies.Count)
        return false;
    bool Same(PostingSet x, PostingSet y) => x.Ids(a.TestCount).SequenceEqual(y.Ids(b.TestCount));
    return Same(a.Uncertain, b.Uncertain) && Same(a.ResourceUncertain, b.ResourceUncertain)
        && Same(a.Theories, b.Theories) && a.Dependencies.All(p =>
            b.Dependencies.TryGetValue(p.Key, out var other) && Same(p.Value, other));
}

internal sealed record Measurement(string Mode, double Seconds, int ExitCode, bool TimedOut,
    bool Valid, int Rows, int Passed, int Skipped, int? Methods, double? ReconciliationSeconds,
    JsonElement? HostMetrics = null);
