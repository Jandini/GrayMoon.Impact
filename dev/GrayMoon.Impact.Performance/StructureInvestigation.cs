using System.Text.Json;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;

internal static class StructureInvestigation
{
    internal static async Task RunAsync(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("structure <baseline> <worktree> <project> <output>");
        var gate = new ProcessGate();
        var token = CancellationToken.None;
        var root = Path.GetFullPath(args[0]);
        var child = Path.GetFullPath(args[1]);
        var project = args[2];
        var output = Path.GetFullPath(args[3]);
        Directory.CreateDirectory(output);
        async Task<StructureFingerprint> Observe(string path)
        {
            var git = await GitAdapter.OpenAsync(gate, path, token);
            var graph = (await new ImpactAnalyzer(gate).AnalyzeAsync(new AnalysisRequest(git.Root)
                { All = true, AllowChanges = true, Configuration = "Debug" }, token)).Projects!;
            var test = graph.Projects.Single(p => p.Path == project);
            var prepared = await new IndexBuilder(gate).PrepareAsync(git.Root, "Debug", test,
                IndexBuilder.Closure(test, graph), Path.Combine(AppContext.BaseDirectory, "GrayMoon.Impact.Recorder.dll"),
                token, new IndexRecordingProgress(IndexRecordingPhase.Building) { Project = test.Path },
                p => Console.WriteLine($"STRUCTURE PREPARE {p.Phase} {p.Detail}"), TimeSpan.FromMinutes(15));
            try { return prepared.Weaver.Structure; }
            finally { IndexBuilder.DeleteStaging(prepared.Staging); }
        }
        var a = await Observe(root);
        var b = await Observe(child);
        const string path = "src/GrayMoon.App/Services/Queries/WorkspaceRepositoryLinkListQueryService.cs";
        var file = Path.Combine(child, path);
        var original = File.ReadAllText(file);
        const string old = "Math.Max(1, request.PageSize) + 1";
        if (original.Split(old, StringSplitOptions.None).Length != 2) throw new InvalidDataException("Unexpected pinned expression.");
        StructureFingerprint c;
        try
        {
            File.WriteAllText(file, original.Replace(old, "1 + Math.Max(1, request.PageSize)", StringComparison.Ordinal));
            c = await Observe(child);
        }
        finally { File.WriteAllText(file, original); }

        object Compare(string label, StructureFingerprint before, StructureFingerprint after)
        {
            var oldDiff = StructureFingerprint.Differences(before.OriginalEntries, after.OriginalEntries);
            var strictDiff = StructureFingerprint.Differences(before.Entries, after.Entries);
            var initializers = before.Initializers.Keys.Union(after.Initializers.Keys, StringComparer.Ordinal)
                .Where(key => before.Initializers.GetValueOrDefault(key) != after.Initializers.GetValueOrDefault(key))
                .Select(key => new { key, before = before.Initializers.GetValueOrDefault(key), after = after.Initializers.GetValueOrDefault(key) }).ToArray();
            return new { label, originalDifferences = oldDiff, strictDifferences = strictDiff,
                strictCompatible = before.Signature.Length != 0 && before.Signature == after.Signature,
                initializerDifferences = initializers, beforeErrors = before.Errors, afterErrors = after.Errors };
        }
        var report = new { project, relocation = Compare("same commit / sibling", a, b),
            leaf = Compare("same worktree / leaf edit", b, c), combined = Compare("baseline / edited sibling", a, c) };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(output, "structure.json"), json);
        Console.WriteLine("STRUCTURE COMPARISON " + JsonSerializer.Serialize(report));
        if (a.Signature.Length == 0 || a.Signature != b.Signature || a.Signature != c.Signature)
            throw new InvalidDataException("Strict structure is not comparable; inspect exact member differences before recording tests.");
    }
}
