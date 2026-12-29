using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Selection;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Analysis;

/// <summary>
/// "core" has one file for each case, and "core.tests" has its tests. "more.tests" refers to "core.tests" and uses its
/// helper. The tests only read this repository.
/// </summary>
public sealed class ClassFixture : ProviderFixture
{
    /// <summary>The provider needs one processor for each call.</summary>
    private readonly SemaphoreSlim _limit = new(4);

    public async Task<ClassPlan> SelectAsync(IProcessGate? gate, params ChangedFile[] files)
    {
        await _limit.WaitAsync();
        try
        {
            return await SelectAsync(false, gate, files);
        }
        finally
        {
            _limit.Release();
        }
    }

    public Task<ClassPlan> SelectPathsAsync(params string[] changed) => SelectAsync(null, [.. changed.Select(path => new ChangedFile(path, ChangeKind.Modified))]);

    public ClassFixture()
    {
        Core("Leaf", "public class Leaf { public int V() => 1; }");
        Core("Middle", "public class Middle { public int V => new Leaf().V(); }");
        Tests("MiddleTests", "Middle");
        Tests("LeafChecks", "Leaf");

        // The search must go through each of these files, which is more than the default depth of the provider.
        Core("Chain0", "public class Chain0 { public int V() => 1; }");
        for (var index = 1; index <= 7; index++)
            Core($"Chain{index}", $"public class Chain{index} {{ public int V() => new Chain{index - 1}().V(); }}");
        Tests("ChainTests", "Chain7");

        Core("NoUser", "public class NoUser { }");
        Core("Part", "public partial class Part { public int V() => W(); }");
        Core("Part.More", "public partial class Part { public int W() => 1; }");
        Tests("PartTests", "Part");

        Core("Helped", "public class Helped { }");
        WriteCode("core.tests/Helper.cs", "namespace N; public class Helper { public Helped Value = new Helped(); }");
        WriteCode("core.tests/HelperUserTests.cs", "using Xunit; namespace N; public class HelperUserTests { [Fact] public void T() { Assert.NotNull(new Helper()); } }");

        Core("Based", "public class Based { }");
        WriteCode("core.tests/BaseTests.cs", "using Xunit; namespace N; public class BaseTests { [Fact] public void T() { Assert.NotNull(new Based()); } }");
        WriteCode("core.tests/DerivedTests.cs", "using Xunit; namespace N; public class DerivedTests : BaseTests { [Fact] public void U() { } }");

        Core("Odd", "public class Odd { }");
        WriteCode("core.tests/OddTests.cs", "using Xunit;\n#if X\n#endif\nnamespace N; public class OddTests { [Fact] public void T() { Assert.NotNull(new Odd()); } }");

        Core("Long", "public class Long { }");
        WriteCode("core.tests/LongTests.cs", "using Xunit; namespace N; " + string.Concat(Enumerable.Range(0, 100).Select(index =>
            $"public class {new string('L', 150)}{index}Tests {{ [Fact] public void T() {{ Assert.NotNull(new Long()); }} }}\n")));

        Core("Shared", "public class Shared { }");
        Tests("SharedTests", "Shared");
        WriteCode("more.tests/MoreSharedTests.cs", "using Xunit; namespace N; public class MoreSharedTests { [Fact] public void T() { Assert.NotNull(new Shared()); } }");
        WriteCode("more.tests/MoreHelperTests.cs", "using Xunit; namespace N; public class MoreHelperTests { [Fact] public void T() { Assert.NotNull(new Helper()); } }");
        WriteCode("more.tests/MoreHelpedTests.cs", "using Xunit; namespace N; public class MoreHelpedTests { [Fact] public void T() { Assert.NotNull(new Helped()); } }");

        Git.Write("core/data.json", "{}");
        WriteCode("mtp/M.cs", "namespace N; public class M { }");
        WriteCode("linked/L.cs", "namespace N; public class L { }");
        WriteCode("elsewhere/LinkedTests.cs", "using Xunit; namespace N; public class LinkedTests { [Fact] public void T() { } }");
        WriteCode("mtp.tests/MTests.cs", "using Xunit; namespace N; public class MTests { [Fact] public void T() { Assert.NotNull(new M()); } }");
        WriteCode("linked.tests/LTests.cs", "using Xunit; namespace N; public class LTests { [Fact] public void T() { Assert.NotNull(new L()); } }");
        WriteCode("odd+name/O.cs", "namespace N; public class O { }");

        AddProject("core", false);
        AddProject("mtp", false);
        AddProject("linked", false);
        AddProject("core.tests", true, ["core/core.csproj"]);
        AddProject("more.tests", true, ["core/core.csproj", "core.tests/core.tests.csproj"]);
        AddProject("mtp.tests", true, ["mtp/mtp.csproj"], mtp: true);
        AddProject("linked.tests", true, ["linked/linked.csproj"], linked: ["elsewhere/LinkedTests.cs"]);
        AddProject("odd+name", true);
        if (ProviderCommandIsThere)
            CreateIndex();
    }

    private static bool ProviderCommandIsThere => new ProviderFactAttribute().Skip is null;

    private void Core(string name, string text) => WriteCode($"core/{name}.cs", "namespace N; " + text);

    private void Tests(string name, string type) =>
        WriteCode($"core.tests/{name}.cs", $"using Xunit; namespace N; public class {name} {{ [Fact] public void T() {{ Assert.Equal(1, new {type}().GetHashCode()); }} }}");
}

public sealed class ClassAnalyzerTests(ClassFixture fixture) : IClassFixture<ClassFixture>
{
    private const string MoreIsWhole = "; more.tests: whole no-provider-tests ";

    private async Task CheckAsync(string expected, params string[] changed) =>
        Assert.Equal(expected, ProviderFixture.Text(await fixture.SelectPathsAsync(changed)));

    private async Task CheckCoreAsync(string expected, params string[] changed) =>
        Assert.Equal("core.tests: " + expected, ProviderFixture.Text(await fixture.SelectPathsAsync(changed)).Split(';')[0]);

    [ProviderFact]
    public async Task Selects_the_classes_that_use_the_change()
    {
        // "LeafChecks" has no name that the provider knows as a test.
        await Task.WhenAll(
            CheckAsync("core.tests: N.LeafChecks N.MiddleTests" + MoreIsWhole + "core/Leaf.cs", "core/Leaf.cs"),
            CheckCoreAsync("N.LeafChecks N.MiddleTests N.SharedTests", "core/Leaf.cs", "core/Shared.cs"),
            CheckCoreAsync("N.ChainTests", "core/Chain0.cs"),
            CheckCoreAsync("N.SharedTests", "core.tests/SharedTests.cs"),
            CheckAsync("core.tests: N.SharedTests; more.tests: whole support-file-affected core.tests/SharedTests.cs", "core/Shared.cs"));
    }

    [ProviderFact]
    public async Task Keeps_the_whole_project_for_each_doubt_about_a_file()
    {
        await Task.WhenAll(
            CheckCoreAsync("whole no-provider-tests core/NoUser.cs", "core/NoUser.cs"),
            CheckCoreAsync("whole no-provider-tests core/NoUser.cs", "core/Leaf.cs", "core/NoUser.cs"),
            CheckCoreAsync("whole not-csharp core/data.json", "core/Leaf.cs", "core/data.json"),
            CheckCoreAsync("whole partial-type core/Part.More.cs", "core/Part.More.cs"),
            CheckCoreAsync("whole support-file-changed core.tests/Helper.cs", "core.tests/Helper.cs"),
            CheckCoreAsync("whole support-file-affected core.tests/Helper.cs", "core/Helped.cs"),
            CheckCoreAsync("whole support-file-affected core.tests/BaseTests.cs", "core/Based.cs"),
            CheckCoreAsync("whole class-not-certain core.tests/OddTests.cs", "core/Odd.cs"),
            CheckCoreAsync("whole filter-too-long", "core/Long.cs"),
            CheckAsync("linked.tests: whole class-not-certain elsewhere/LinkedTests.cs", "linked/L.cs"));
    }

    [ProviderFact]
    public async Task A_support_file_of_a_referenced_test_project_keeps_the_whole_project()
    {
        // The search stops at the helper, so the provider does not return "MoreHelperTests".
        Assert.EndsWith("more.tests: whole support-file-affected core.tests/Helper.cs", ProviderFixture.Text(await fixture.SelectPathsAsync("core/Helped.cs")));
        Assert.EndsWith("more.tests: whole no-provider-tests core.tests/Helper.cs", ProviderFixture.Text(await fixture.SelectPathsAsync("core.tests/Helper.cs")));
    }

    [ProviderFact]
    public async Task Keeps_the_whole_project_for_a_change_that_the_provider_cannot_get()
    {
        await Task.WhenAll(
            CheckAsync("mtp.tests: whole mtp-project", "mtp/M.cs"),
            CheckAsync("odd+name: whole path-not-supported odd+name/odd+name.csproj", "odd+name/O.cs"),
            CheckCoreAsync("whole path-not-supported core/a\nb.cs", "core/a\nb.cs"),
            CheckCoreAsync("whole too-many-files", [.. Enumerable.Range(0, ClassAnalyzer.MaxFiles + 1).Select(index => $"core/F{index}.cs")]));
        var deleted = await fixture.SelectAsync(false, null, [new ChangedFile("core/Gone.cs", ChangeKind.Deleted), new ChangedFile("core/Leaf.cs", ChangeKind.Modified)]);
        Assert.StartsWith("core.tests: whole file-deleted core/Gone.cs", ProviderFixture.Text(deleted));
    }

    [ProviderFact]
    public async Task A_full_suite_stays_the_full_suite_without_a_call_of_the_provider()
    {
        var plan = await fixture.SelectAsync(true, new AnswerGate((_, _) => throw new InvalidOperationException()), [new ChangedFile("Directory.Build.props", ChangeKind.Modified)]);

        Assert.Equal(5, plan.Decisions.Count);
        Assert.All(plan.Decisions, decision => Assert.Null(decision.Classes));
        Assert.Null(plan.ProviderVersion);
    }

    [ProviderFact]
    public async Task Keeps_the_whole_project_when_the_provider_is_missing_or_its_folder_is_different()
    {
        ChangedFile[] leaf = [new ChangedFile("core/Leaf.cs", ChangeKind.Modified)];
        using var other = new TempFolder();
        other.Write("core/Leaf.cs", "public class Leaf { }");
        Directory.CreateDirectory(Path.Combine(fixture.Git.Root, "core", "core"));
        File.Copy(Path.Combine(fixture.Git.Root, "core", "Leaf.cs"), Path.Combine(fixture.Git.Root, "core", "core", "Leaf.cs"));

        var missing = await fixture.SelectAsync(true, null, leaf, searchPath: "");
        var noIndex = await fixture.SelectAsync(true, null, leaf, root: other.Path);
        var parent = await fixture.SelectAsync(false, null, leaf, root: Path.Combine(fixture.Git.Root, "core"));
        Directory.Delete(Path.Combine(fixture.Git.Root, "core", "core"), recursive: true);

        Assert.StartsWith("core.tests: whole provider-error", ProviderFixture.Text(missing));
        Assert.StartsWith("core.tests: whole index-not-usable", ProviderFixture.Text(noIndex));
        Assert.False(Directory.Exists(Path.Combine(other.Path, ".codegraph")));
        Assert.StartsWith("core.tests: whole index-not-usable", ProviderFixture.Text(parent));
        Assert.Contains("different folder", parent.ProviderMessage);
    }

    /// <summary>The real answers with one change, for states that are difficult to create.</summary>
    [ProviderFact]
    public async Task Keeps_the_whole_project_for_each_answer_that_is_not_complete()
    {
        async Task Check(string code, Func<string, string, string> change)
        {
            var plan = await fixture.SelectAsync(new AnswerGate(change), new ChangedFile("core/Leaf.cs", ChangeKind.Modified));
            Assert.True(ProviderFixture.Text(plan).StartsWith($"core.tests: whole {code}", StringComparison.Ordinal), $"{code}: {ProviderFixture.Text(plan)} {plan.ProviderMessage}");
            Assert.NotNull(plan.ProviderMessage);
        }

        Func<string, string, string> Status(string from, string to) => (command, answer) =>
        {
            Assert.True(command != "status" || answer.Contains(from), answer);
            return command == "status" ? answer.Replace(from, to) : answer;
        };

        await Task.WhenAll(
            Check("provider-version", (command, answer) => command == "--version" ? "1.6.8" : answer),
            Check("provider-error", (command, answer) => command == "affected" ? "" : answer),
            Check("provider-error", (command, answer) => command == "affected" ? "{}" : answer),
            Check("provider-error", (command, answer) => command == "query" ? "[{}]" : answer),
            Check("provider-error", (_, _) => throw new ImpactException(ImpactExitCode.Prerequisite, "It does not start.")),
            Check("index-incomplete", Status("\"state\":\"complete\"", "\"state\":\"partial\"")),
            Check("index-incomplete", Status("\"rebuildInProgress\":false", "\"rebuildInProgress\":true")),
            Check("index-incomplete", Status("\"reindexRecommended\":false", "\"reindexRecommended\":true")),
            Check("index-incomplete", Status("\"pendingRefs\":0", "\"pendingRefs\":1")),
            Check("index-incomplete", Status("\"filesNeedingReindex\":0", "\"filesNeedingReindex\":1")),
            Check("index-incomplete", Status("\"filesWithParseErrors\":0", "\"filesWithParseErrors\":1")),
            Check("index-not-usable", Status("\"worktreeMismatch\":null", "\"worktreeMismatch\":{}")),
            Check("file-over-limit", Status("\"filesOverSizeLimit\":0", "\"filesOverSizeLimit\":51")));
    }

    private sealed class AnswerGate(Func<string, string, string> change) : IProcessGate
    {
        private readonly ProcessGate _gate = new();

        public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
        {
            var result = await _gate.RunAsync(request, cancellationToken);
            return result with { Output = change(request.Arguments[ProviderFixture.Command.FirstArguments.Count], result.Output) };
        }
    }
}

/// <summary>Each test changes its own repository.</summary>
public sealed class ClassIndexTests : ProviderFixture
{
    private const string LeafChanged = "core.tests: N.ATests";

    private static readonly ChangedFile[] Leaf = [new("core/Leaf.cs", ChangeKind.Modified)];

    private void Create()
    {
        WriteCode("core/Leaf.cs", "namespace N; public class Leaf { }");
        WriteCode("core.tests/ATests.cs", "using Xunit; namespace N; public class ATests { [Fact] public void T() { Assert.NotNull(new Leaf()); } }");
        AddProject("core", false);
        AddProject("core.tests", true, ["core/core.csproj"]);
        CreateIndex();
    }

    [ProviderFact]
    public async Task Only_a_run_updates_an_index_that_is_not_current()
    {
        Create();
        WriteCode("core.tests/BTests.cs", "using Xunit; namespace N; public class BTests { [Fact] public void T() { Assert.NotNull(new Leaf()); } }");
        AddProject("core.tests", true, ["core/core.csproj"]);

        var analyze = await SelectAsync(false, null, Leaf);
        var run = await SelectAsync(true, null, Leaf);
        var again = await SelectAsync(true, null, Leaf);

        Assert.Equal(("core.tests: whole index-not-usable", false), (Text(analyze), analyze.IndexUpdated));
        Assert.Equal(("core.tests: N.ATests N.BTests", true), (Text(run), run.IndexUpdated));
        Assert.Equal(("core.tests: N.ATests N.BTests", false), (Text(again), again.IndexUpdated));
    }

    [ProviderFact]
    public async Task A_large_file_is_important_only_when_it_is_a_csharp_file()
    {
        Create();
        var large = new string(' ', 5 * 1024 * 1024);
        Git.Write("core/large.js", "var a = 1;" + large);
        var script = await SelectAsync(true, null, Leaf);
        WriteCode("core/Large.cs", "namespace N; public class Large { }" + large);
        var source = await SelectAsync(true, null, Leaf);

        Assert.Equal(LeafChanged, Text(script));
        Assert.Equal("core.tests: whole file-over-limit", Text(source));
    }
}
