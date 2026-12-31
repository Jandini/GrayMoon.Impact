using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;

internal sealed class Investigation(string root, string projectPath, string output, string metricsRecorder)
{
    private readonly ProcessGate _gate = new();
    private readonly CancellationToken _token = CancellationToken.None;
    private readonly string _runtime = Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll");
    private readonly TimeSpan _timeout = TimeSpan.FromMinutes(90);
    private readonly object _console = new();

    internal static async Task RunAsync(string[] args)
    {
        if (args.Length != 5)
            throw new ArgumentException("phase2 <Configuration|Profile|Shards|Differential> <checkout> <project> <evidence> <metrics recorder>");
        var runner = new Investigation(Path.GetFullPath(args[1]), args[2].Replace('\\', '/'),
            Path.GetFullPath(args[3]), Path.GetFullPath(args[4]));
        Directory.CreateDirectory(runner.outputPath);
        await runner.Run(args[0]);
    }

    private string outputPath => output;
    private void Log(string line) { lock (_console) Console.WriteLine(line); }

    private async Task Run(string kind)
    {
        var git = await GitAdapter.OpenAsync(_gate, root, _token);
        var before = await git.ReadChangeSetAsync(new ComparisonRequest(), _token);
        if (before.Files.Count != 0) throw new InvalidDataException("Checkout is not clean.");
        var fingerprint = await git.ReadFingerprintAsync(before, _token);
        switch (kind)
        {
            case "Configuration": await Configurations(); break;
            case "GC": await GarbageCollection(); break;
            case "Profile": await Profile(); break;
            case "Shards": await Shards(); break;
            case "Differential": await Differential(before.Comparison.Head); break;
            default: throw new ArgumentException("Unknown investigation: " + kind);
        }
        var after = await git.ReadChangeSetAsync(new ComparisonRequest(), _token);
        if (after.Comparison != before.Comparison || after.Files.Count != 0 ||
            await git.ReadFingerprintAsync(after, _token) != fingerprint)
            throw new InvalidDataException("Original checkout changed during experiment.");
    }

    private async Task<IndexBuilder.PreparedRecording> Prepare(string checkout, string configuration)
    {
        var analysis = await new ImpactAnalyzer(_gate).AnalyzeAsync(new AnalysisRequest(checkout)
        {
            All = true, AllowChanges = true, Configuration = configuration,
        }, _token);
        var graph = analysis.Projects!;
        var project = graph.Projects.Single(p => p.Path.Replace('\\', '/') == projectPath && p.IsTestProject);
        if (project.UsesMtp || project.TestFrameworkCount != 1)
            throw new InvalidDataException("Only single-target xUnit/VSTest supported.");
        var state = new IndexRecordingProgress(IndexRecordingPhase.Building) { Project = project.Path };
        var prepared = await new IndexBuilder(_gate).PrepareAsync(checkout, configuration, project,
            IndexBuilder.Closure(project, graph), _runtime, _token, state,
            p => Log($"PREPARE {configuration} {p.Phase} {p.Detail}"), TimeSpan.FromMinutes(15));
        Log("PREPARATION " + JsonSerializer.Serialize(new { configuration, buildSeconds = prepared.BuildMs / 1000.0, weaveSeconds = prepared.PreparationMs / 1000.0 }));
        return prepared;
    }

    private sealed record Observation(string Label, double Seconds, double ReconciliationSeconds,
        RecordedProject Index, ResultFile Trx, string TrxPath, JsonElement Metrics);

    private async Task<Observation> Record(IndexBuilder.PreparedRecording prepared, string configuration, string label,
        string? filter = null, bool profile = false, bool? serverGc = null)
    {
        var dir = Path.Combine(output, label);
        Directory.CreateDirectory(dir);
        var staging = Path.Combine(Path.GetDirectoryName(prepared.Staging)!, ".gm-impact-record-" + Guid.NewGuid().ToString("N"));
        var temp = Directory.CreateTempSubdirectory("gm-impact-investigation-").FullName;
        Directory.CreateDirectory(staging);
        try
        {
            IndexBuilder.CopyTree(prepared.Staging, staging, _token);
            var assembly = Path.Combine(staging, Path.GetFileName(prepared.Assembly));
            var settings = Path.Combine(staging, "impact.runsettings");
            var xml = XDocument.Load(settings);
            var runtime = Path.Combine(staging, Path.GetFileName(_runtime));
            File.Copy(metricsRecorder, runtime, overwrite: true);
            var collector = xml.Descendants("InProcDataCollector").Single();
            collector.SetAttributeValue("codebase", runtime);
            if (filter is not null)
                xml.Root!.Element("RunConfiguration")!.Add(new XElement("TestCaseFilter", filter));
            xml.Save(settings);
            if (filter is not null) File.WriteAllText(Path.Combine(dir, "filter.txt"), filter);
            var evidence = Path.Combine(staging, "impact-record.txt");
            var trx = Path.Combine(staging, "impact-record.trx");
            var request = DotnetCommand.Create(prepared.Root, _timeout, "vstest", assembly,
                "/Settings:" + settings, "/TestAdapterPath:" + staging, "/ResultsDirectory:" + staging,
                "/Logger:trx;LogFileName=impact-record.trx");
            var environment = new Dictionary<string, string?>(request.Environment)
            {
                ["GRAYMOON_IMPACT_RECORDING"] = evidence,
                ["GRAYMOON_IMPACT_RECORDING_PROGRESS"] = null,
                ["GRAYMOON_IMPACT_BENCHMARK_METRICS"] = Path.Combine(dir, "host-metrics.json"),
                ["GRAYMOON_IMPACT_CASE_ALLOCATIONS"] = profile ? Path.Combine(dir, "case-allocations.tsv") : null,
                ["TEMP"] = temp, ["TMP"] = temp, ["TMPDIR"] = temp,
                ["GIT_TRACE2_EVENT"] = null,
            };
            if (serverGc is { } gc) environment["DOTNET_gcServer"] = gc ? "1" : "0";
            if (profile)
            {
                var trace = Path.Combine(dir, "git-trace");
                Directory.CreateDirectory(trace);
                environment["GIT_TRACE2_EVENT"] = trace;
                environment["GIT_TRACE2_MAX_FILES"] = "0";
                environment["GIT_TRACE2_EVENT_BRIEF"] = "1";
            }
            Log($"START {label} {configuration}");
            var clock = Stopwatch.StartNew();
            var execution = _gate.RunAsync(request with { Environment = environment, OutputLimit = 16 * 1024 * 1024 }, _token);
            while (await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(30))) != execution)
                Log($"RUNNING {label} {clock.Elapsed:c}");
            var result = await execution;
            clock.Stop();
            File.WriteAllText(Path.Combine(dir, "stdout.txt"), result.Output);
            File.WriteAllText(Path.Combine(dir, "stderr.txt"), result.Error);
            var savedTrx = Path.Combine(dir, "results.trx");
            if (File.Exists(trx)) File.Copy(trx, savedTrx);
            if (!result.Succeeded)
                throw new InvalidDataException($"Execution {label} failed (exit {result.ExitCode}, timeout {result.TimedOut}): {DotnetCommand.LastLines(result, 30)}");
            var reconcile = Stopwatch.StartNew();
            var indexed = RecordingReader.Read(prepared.Project.Path, evidence, trx, prepared.Root, prepared.Weaver.Sites);
            reconcile.Stop();
            var rows = ResultFile.Read(trx);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "host-metrics.json")));
            var metrics = doc.RootElement.Clone();
            var git = await GitAdapter.OpenAsync(_gate, prepared.Root, _token);
            var changes = await git.ReadChangeSetAsync(new ComparisonRequest(), _token);
            if (changes.Files.Count != 0) throw new InvalidDataException("Tests modified tracked inputs: " + label);
            CompactIndexCodec.Write(Path.Combine(dir, "evidence.gmi"), new DependencyIndex(IndexStore.Version,
                prepared.Root, changes.Comparison.Head, configuration, [prepared.Project.Path], [indexed]));
            var observation = new Observation(label, clock.Elapsed.TotalSeconds, reconcile.Elapsed.TotalSeconds,
                indexed, rows, savedTrx, metrics);
            Save(dir, "measurement", new
            {
                label, configuration, seconds = observation.Seconds, reconciliationSeconds = observation.ReconciliationSeconds,
                rows = rows.Tests.Count, passed = rows.Tests.Count(t => t.Status == TestResultStatus.Passed),
                skipped = rows.Tests.Count(t => t.Status == TestResultStatus.Skipped), methods = indexed.TestCount,
                managedUncertain = indexed.UncertainCount, resourceUncertain = indexed.ResourceUncertainCount, metrics,
            });
            return observation;
        }
        finally
        {
            IndexBuilder.DeleteStaging(staging);
            IndexBuilder.DeleteStaging(temp);
        }
    }

    private void Save(string dir, string name, object data)
    {
        File.WriteAllText(Path.Combine(dir, name + ".json"), JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        Log(name.ToUpperInvariant() + " " + JsonSerializer.Serialize(data));
    }

    private static string[] Rows(IEnumerable<TestResult> tests) => tests.Select(t =>
        JsonSerializer.Serialize(new { t.ClassName, t.MethodName, t.Name, t.Status })).Order(StringComparer.Ordinal).ToArray();

    private async Task Configurations()
    {
        // Two paired observations per configuration on the same runner. Each
        // preparation is separate so actual configuration-specific IL is woven.
        var observations = new List<Observation>();
        foreach (var (config, label) in new[] { ("Debug", "debug-1"), ("Release", "release-1"), ("Release", "release-2"), ("Debug", "debug-2") })
        {
            var prepared = await Prepare(root, config);
            try { observations.Add(await Record(prepared, config, label)); }
            finally { IndexBuilder.DeleteStaging(prepared.Staging); }
        }
        var a = observations[0];
        var b = observations[1];
        var c = observations[2];
        var d = observations[3];
        var sameRows = observations.All(x => Rows(a.Trx.Tests).SequenceEqual(Rows(x.Trx.Tests), StringComparer.Ordinal));
        Save(output, "configuration-comparison", new
        {
            rowMatches = sameRows, debugMeanSeconds = (a.Seconds + d.Seconds) / 2,
            releaseMeanSeconds = (b.Seconds + c.Seconds) / 2,
            pairedObservedRatios = new[] { a.Seconds / b.Seconds, d.Seconds / c.Seconds },
            significantExecutionReduction = sameRows && b.Seconds <= .9 * a.Seconds && c.Seconds <= .9 * d.Seconds,
            debugRepeat = EvidenceComparison.Compare(a.Index, d.Index),
            releaseRepeat = EvidenceComparison.Compare(b.Index, c.Index),
            releaseVsDebug = EvidenceComparison.Compare(a.Index, b.Index),
            warning = "Different build configurations have different IL and must retain separate indexes. Equal results do not prove selection equivalence.",
        });
    }

    private async Task GarbageCollection()
    {
        var prepared = await Prepare(root, "Release");
        try
        {
            var observations = new List<Observation>();
            foreach (var (server, label) in new[] { (false, "workstation-1"), (true, "server-1"), (true, "server-2"), (false, "workstation-2") })
            {
                var result = await Record(prepared, "Release", label, serverGc: server);
                if (result.Metrics.GetProperty("serverGC").GetBoolean() != server)
                    throw new InvalidDataException("Requested GC mode was not used by the testhost.");
                observations.Add(result);
            }
            var a = observations[0]; var b = observations[1]; var c = observations[2]; var d = observations[3];
            var rowMatches = observations.All(x => Rows(a.Trx.Tests).SequenceEqual(Rows(x.Trx.Tests), StringComparer.Ordinal));
            var differences = observations.Skip(1).Select(x => EvidenceComparison.Compare(a.Index, x.Index)).ToArray();
            Save(output, "gc-comparison", new
            {
                rowMatches, workstationMeanSeconds = (a.Seconds + d.Seconds) / 2, serverMeanSeconds = (b.Seconds + c.Seconds) / 2,
                pairedObservedRatios = new[] { a.Seconds / b.Seconds, d.Seconds / c.Seconds },
                significant = rowMatches && differences.All(x => x.Exact) && b.Seconds <= .9 * a.Seconds && c.Seconds <= .9 * d.Seconds,
                differences,
            });
        }
        finally { IndexBuilder.DeleteStaging(prepared.Staging); }
    }

    private async Task Profile()
    {
        var prepared = await Prepare(root, "Debug");
        try
        {
            var result = await Record(prepared, "Debug", "profile", profile: true);
            var dir = Path.Combine(output, "profile");
            var allocations = File.ReadLines(Path.Combine(dir, "case-allocations.tsv")).Select(line =>
            {
                var fields = line.Split('\t');
                var name = TestIdentity.Normalize(Encoding.UTF8.GetString(Convert.FromBase64String(fields[1])));
                return (Name: name, Bytes: long.Parse(fields[2], CultureInfo.InvariantCulture),
                    Seconds: double.Parse(fields[3], CultureInfo.InvariantCulture));
            }).ToArray();
            var classes = allocations.GroupBy(x => x.Name[..Math.Max(0, x.Name.LastIndexOf('.'))])
                .Select(g => new { className = g.Key, events = g.Count(), allocatedBytes = g.Sum(x => x.Bytes), eventSeconds = g.Sum(x => x.Seconds) })
                .OrderByDescending(x => x.allocatedBytes).ToArray();
            File.WriteAllText(Path.Combine(dir, "allocation-classes.json"), JsonSerializer.Serialize(classes));
            var gitTrace = InvestigationDiagnostics.GitTrace(Path.Combine(dir, "git-trace"));
            System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(dir, "git-trace"), Path.Combine(dir, "git-trace.zip"));
            IndexBuilder.DeleteStaging(Path.Combine(dir, "git-trace"));
            var trxClasses = InvestigationDiagnostics.ClassDurations(result.TrxPath)
                .OrderByDescending(x => x.Seconds).ToArray();
            File.WriteAllText(Path.Combine(dir, "trx-class-durations.json"), JsonSerializer.Serialize(trxClasses));
            Save(output, "profile-summary", new
            {
                label = projectPath, eventCount = allocations.Length, attributedBytes = allocations.Sum(x => x.Bytes),
                topAllocationClasses = classes.Take(20), topTimeClasses = trxClasses.Take(20),
                topAllocationMethods = allocations.GroupBy(x => x.Name)
                    .Select(g => new { method = g.Key, allocatedBytes = g.Sum(x => x.Bytes), seconds = g.Sum(x => x.Seconds) })
                    .OrderByDescending(x => x.allocatedBytes).Take(20),
                git = gitTrace,
                note = "Approximate process-wide allocation deltas, not allocation stacks. Tracing overhead excludes this run from speedup comparisons.",
            });
        }
        finally { IndexBuilder.DeleteStaging(prepared.Staging); }
    }

    private async Task Shards()
    {
        var prepared = await Prepare(root, "Debug");
        try
        {
            var serial = await Record(prepared, "Debug", "serial");
            var groups = ShardPlanning.Build(prepared.Assembly, InvestigationDiagnostics.ClassDurations(serial.TrxPath));
            var plan = ShardPlanning.Balance(groups, Math.Min(4, Environment.ProcessorCount));
            Save(output, "shard-plan", plan);
            if (plan.Parallel.Length < 2)
            {
                Log("SHARDING NOT ELIGIBLE: fewer than two independent collection groups.");
                return;
            }
            var watch = Stopwatch.StartNew();
            var parallel = await Task.WhenAll(plan.Parallel.Select((shard, i) =>
                Record(prepared, "Debug", "shard-" + i, ShardPlanning.Filter(shard.Classes))));
            var all = parallel.ToList();
            if (plan.Exclusive.Length > 0)
                all.Add(await Record(prepared, "Debug", "shard-exclusive", ShardPlanning.Filter(plan.Exclusive)));
            watch.Stop();
            var expected = plan.Parallel.Select(s => s.Classes).Concat(plan.Exclusive.Length > 0 ? new[] { plan.Exclusive } : []).ToArray();
            var validPartitions = all.Zip(expected).All(pair => pair.First.Trx.Tests.Select(t => t.ClassName!)
                .ToHashSet(StringComparer.Ordinal).SetEquals(pair.Second));
            var sameRows = Rows(serial.Trx.Tests).SequenceEqual(Rows(all.SelectMany(x => x.Trx.Tests)), StringComparer.Ordinal);
            var merged = EvidenceComparison.Merge(all.Select(x => x.Index).ToArray());
            var diff = EvidenceComparison.Compare(serial.Index, merged);
            Save(output, "shard-comparison", new
            {
                serialSeconds = serial.Seconds, shardedWallSeconds = watch.Elapsed.TotalSeconds,
                parallelHosts = plan.Parallel.Length, validPartitions, rowMatches = sameRows,
                evidence = diff, observedRatio = serial.Seconds / watch.Elapsed.TotalSeconds,
                validatedSpeedup = validPartitions && sameRows && diff.Exact ? serial.Seconds / watch.Elapsed.TotalSeconds : (double?)null,
                note = "Shared external resources and run-order semantics are not proven safe. No production index publication.",
            });
        }
        finally { IndexBuilder.DeleteStaging(prepared.Staging); }
    }

    private async Task Differential(string baselineCommit)
    {
        const string targetPath = "src/GrayMoon.App/Services/Queries/WorkspaceRepositoryLinkListQueryService.cs";
        var smoke = projectPath == "Smoke.Tests.csproj";
        if (!smoke && !projectPath.Contains("GrayMoon.App.Tests", StringComparison.Ordinal))
            throw new InvalidDataException("Differential pilot is limited to the known App leaf edit.");
        var path = smoke ? "Subject.cs" : targetPath;
        var oldPrepared = await Prepare(root, "Debug");
        Observation baseline;
        try { baseline = await Record(oldPrepared, "Debug", "before-edit"); }
        finally { IndexBuilder.DeleteStaging(oldPrepared.Staging); }
        var selected = baseline.Index.Lookup(path).SelectMany(p => p.Ids(baseline.Index.TestCount))
            .Concat(baseline.Index.Sources.Contains(path) ? baseline.Index.Uncertain.Ids(baseline.Index.TestCount) : [])
            .Distinct().Order().ToArray();
        if (selected.Length == 0 || selected.Length == baseline.Index.TestCount)
            throw new InvalidDataException("Pilot edit did not select a nonempty strict subset.");
        var methods = selected.Select(id => baseline.Index.Names[id]).ToHashSet(StringComparer.Ordinal);
        var theories = baseline.Index.Theories.Ids(baseline.Index.TestCount).ToHashSet();
        var filter = string.Join('|', selected.Select(id => "FullyQualifiedName" +
            (baseline.Index.Counts[id] > 1 || theories.Contains(id) ? "~" : "=") + baseline.Index.Names[id]));
        // Use a second disposable local clone; never mutate the user's input checkout.
        var checkout = Path.Combine(Path.GetDirectoryName(root)!, "differential-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Git(Path.GetDirectoryName(root)!, "clone", "--no-hardlinks", "--no-checkout", root, checkout);
            await Git(checkout, "checkout", "--detach", baselineCommit);
            var fullPath = Path.Combine(checkout, path);
            var old = File.ReadAllText(fullPath);
            var from = smoke ? "i + 1" : "Math.Max(1, request.PageSize) + 1";
            var to = smoke ? "1 + i" : "1 + Math.Max(1, request.PageSize)";
            if (old.Split(from, StringSplitOptions.None).Length != 2)
                throw new InvalidDataException("Expected unique leaf expression was not found.");
            File.WriteAllText(fullPath, old.Replace(from, to, StringComparison.Ordinal));
            await Git(checkout, "add", "--", path);
            await Git(checkout, "-c", "user.name=Benchmark", "-c", "user.email=benchmark@example.com",
                "-c", "commit.gpgsign=false", "commit", "-m", "Benchmark: equivalent leaf expression");
            var newPrepared = await Prepare(checkout, "Debug");
            try
            {
                var partial = await Record(newPrepared, "Debug", "selected-after-edit", filter);
                var full = await Record(newPrepared, "Debug", "full-after-edit");
                var expectedRows = baseline.Trx.Tests.Where(t => methods.Contains(TestIdentity.Method(t)!));
                var subsetMatches = methods.SetEquals(partial.Index.Names) &&
                    Rows(expectedRows).SequenceEqual(Rows(partial.Trx.Tests), StringComparer.Ordinal);
                var fullRowsMatch = Rows(baseline.Trx.Tests).SequenceEqual(Rows(full.Trx.Tests), StringComparer.Ordinal);
                var retained = EvidenceComparison.Merge([baseline.Index, partial.Index]);
                var replaced = EvidenceComparison.Merge([baseline.Index, partial.Index], methods);
                var retainDiff = EvidenceComparison.Compare(full.Index, retained);
                var replaceDiff = EvidenceComparison.Compare(full.Index, replaced);
                var retainedSpeedup = subsetMatches && fullRowsMatch && retainDiff.Exact
                    ? full.Seconds / partial.Seconds : (double?)null;
                Save(output, "differential-comparison", new
                {
                    path, selectedMethods = selected.Length, fullMethods = full.Index.TestCount,
                    selectedRows = partial.Trx.Tests.Count, fullRows = full.Trx.Tests.Count,
                    subsetMatches, fullRowsMatch, partialSeconds = partial.Seconds, fullSeconds = full.Seconds,
                    observedRatio = full.Seconds / partial.Seconds, retainedSpeedup,
                    conservativeUnion = retainDiff, replacement = replaceDiff,
                    note = "One behavior-preserving edit, no mutation-detection claim or index publication. Missing edges may invalidate historical selection.",
                });
            }
            finally { IndexBuilder.DeleteStaging(newPrepared.Staging); }
        }
        finally { IndexBuilder.DeleteStaging(checkout); }
    }

    private async Task Git(string directory, params string[] args)
    {
        var result = await _gate.RunAsync(new ProcessRequest("git", args, directory) { Timeout = TimeSpan.FromMinutes(5) }, _token);
        if (!result.Succeeded) throw new InvalidDataException("Git fixture failed: " + result.Error);
    }
}
