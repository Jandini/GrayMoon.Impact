using System.Text.RegularExpressions;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Provider;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>A repository with a real provider index. The projects are not real, because the class level only uses their data.</summary>
public abstract partial class ProviderFixture : IDisposable
{
    private readonly List<Project> _projects = [];

    public GitFixture Git { get; } = new();

    internal static ProviderCommand Command => ProviderCommand.Find(ProviderFactAttribute.SearchPath)!;

    /// <summary>
    /// Writes each "using" and "namespace" on its own line. The provider does not see a "new" expression in a file that
    /// has a "using" and "namespace N;" on one line.
    /// </summary>
    public void WriteCode(string path, string text) => Git.Write(path, Directive().Replace(text, "$1\n"));

    /// <summary>The project has all files in its folder, and the linked files.</summary>
    public void AddProject(string folder, bool isTest, string[]? references = null, string[]? linked = null, bool mtp = false)
    {
        var path = $"{folder}/{RepoPath.NameOf(folder)}.csproj";
        Git.Write(path, "<Project />");
        var items = Directory.EnumerateFiles(Path.Combine(Git.Root, folder), "*", SearchOption.AllDirectories)
            .Select(file => RepoPath.FromFull(Git.Root, file)!)
            .Concat(linked ?? []);
        _projects.RemoveAll(project => project.Path == path);
        _projects.Add(new Project(path, items.ToHashSet(RepoPath.Comparer), references ?? [], isTest, mtp));
    }

    public void CreateIndex() => Provide("init");

    public void Provide(params string[] arguments)
    {
        var result = new ProcessGate().RunAsync(Command.Create(Git.Root, TimeSpan.FromMinutes(5), arguments), default).GetAwaiter().GetResult();
        Assert.True(result.Succeeded, result.Output + result.Error);
    }

    internal async Task<ClassPlan> SelectAsync(bool mayUpdateIndex, IProcessGate? gate, ChangedFile[] files, string? searchPath = null, string? root = null)
    {
        var graph = new ProjectGraph([.. _projects.OrderBy(project => project.Path, StringComparer.Ordinal)], [], []);
        var plan = new ProjectSelector(graph).Select(new ChangeSet(new Comparison("", "", true, false), files, []));
        return await new ClassAnalyzer(gate ?? new ProcessGate(), searchPath ?? ProviderFactAttribute.SearchPath, root ?? Git.Root, graph)
            .SelectAsync(plan, mayUpdateIndex, default);
    }

    /// <summary>For example "core.tests: N.ATests N.BTests" or "core.tests: whole not-csharp core/data.json".</summary>
    public static string Text(ClassPlan plan) => string.Join("; ", plan.Decisions.Select(decision =>
        $"{RepoPath.FolderOf(decision.Project)}: {(decision.Classes is null ? $"whole {decision.ReasonCode} {decision.Path}".TrimEnd() : string.Join(' ', decision.Classes))}"));

    public void Dispose()
    {
        Git.Dispose();
        GC.SuppressFinalize(this);
    }

    [GeneratedRegex(@"\b((?:using|namespace) [^;()]+;) ")]
    private static partial Regex Directive();
}
