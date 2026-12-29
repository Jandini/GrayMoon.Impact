using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Provider;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Analysis;

/// <summary>
/// Removes test classes from the projects of a plan. For each doubt a project stays whole. It cannot see a use of a type
/// that the provider does not follow, so this level can miss a test.
/// </summary>
internal sealed class ClassAnalyzer(IProcessGate gate, string? searchPath, string root, ProjectGraph graph)
{
    /// <summary>One answer of the provider takes seconds in a large repository.</summary>
    internal const int MaxFiles = 20;

    /// <summary>Windows accepts 32,767 characters for a complete command line, and "dotnet test" sends the filter to more programs.</summary>
    internal const int MaxFilterLength = 16_000;

    private readonly Dictionary<string, CSharpFile?> _files = new(RepoPath.Comparer);
    private readonly Dictionary<string, Dictionary<string, int>> _names = new(RepoPath.Comparer);
    private readonly Dictionary<string, ILookup<string, string>> _types = new(RepoPath.Comparer);

    /// <param name="mayUpdateIndex">False in "analyze", which changes nothing.</param>
    public async Task<ClassPlan> SelectAsync(TestPlan plan, bool mayUpdateIndex, CancellationToken cancellationToken)
    {
        // A reason for the full suite is also a reason for each whole project.
        if (plan.IsFullSuite)
            return new ClassPlan(null, false, null, [.. plan.Projects.Select(project => new ClassDecision(project.Path, null, null, null))]);

        var changed = plan.Files.Where(file => file.Effect == FileEffect.Tests).ToList();
        var decisions = plan.Projects.ToDictionary(project => project.Path, project => FindReason(project, plan.Files, changed), RepoPath.Comparer);

        ClassPlan Create(string? version, bool updated, string? message) =>
            new(version, updated, message, [.. plan.Projects.Select(project => decisions[project.Path]!)]);

        var open = plan.Projects.Where(project => decisions[project.Path] is null).ToList();
        if (open.Count == 0)
            return Create(null, false, null);

        string? version = null;
        var updated = false;
        try
        {
            var command = ProviderCommand.Find(searchPath)
                ?? throw new ProviderException(ReasonCodes.ProviderError, "CodeGraph is not installed.");
            var provider = new CodeGraphAdapter(gate, command, root);
            version = await provider.ReadVersionAsync(cancellationToken).ConfigureAwait(false);
            var status = await provider.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
            if (!status.IsCurrent && mayUpdateIndex)
            {
                updated = true;
                await provider.SyncAsync(cancellationToken).ConfigureAwait(false);
                status = await provider.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!status.IsCurrent)
                throw new ProviderException(ReasonCodes.IndexNotUsable, "The provider index is not current. 'analyze' does not update it.");

            var affected = new Dictionary<string, IReadOnlyList<string>>(RepoPath.Comparer);
            var folders = open.Select(project => project.Folder).ToList();
            foreach (var file in changed.Where(file => file.TestProjects.Any(path => decisions[path] is null)))
                affected[file.File.Path] = await provider.ReadAffectedTestsAsync(file.File.Path, folders, status, cancellationToken).ConfigureAwait(false);
            foreach (var project in open)
                decisions[project.Path] = await DecideAsync(provider, project, changed, affected, cancellationToken).ConfigureAwait(false);
            return Create(version, updated, null);
        }
        catch (ProviderException ex)
        {
            foreach (var project in open)
                decisions[project.Path] = new ClassDecision(project.Path, null, ex.ReasonCode, null);
            return Create(version, updated, ex.Message);
        }
    }

    /// <summary>The reasons that do not need the provider.</summary>
    private ClassDecision? FindReason(Project project, IReadOnlyList<FileDecision> files, List<FileDecision> changed)
    {
        ClassDecision Whole(string code, string? path = null) => new(project.Path, null, code, path);

        if (project.UsesMtp)
            return Whole(ReasonCodes.MtpProject);
        // The provider index has no data of a deleted file.
        if (files.FirstOrDefault(file => file.File.Kind == ChangeKind.Deleted) is { } deleted)
            return Whole(ReasonCodes.FileDeleted, deleted.File.Path);
        if (files.Count(file => IsCSharp(file.File.Path)) > MaxFiles)
            return Whole(ReasonCodes.TooManyFiles);
        if (!project.Folder.All(character => char.IsLetterOrDigit(character) || character is '/' or '.' or '_' or '-' or ' '))
            return Whole(ReasonCodes.PathNotSupported, project.Path);
        // The provider returns the files in the folder of the project. It does not return a linked file from a different folder.
        if (project.Items.Order(StringComparer.Ordinal).FirstOrDefault(item => IsCSharp(item) && !IsInFolder(item, project.Folder) && ReadFile(item)?.HasTests != false) is { } linked)
            return Whole(ReasonCodes.ClassNotCertain, linked);

        foreach (var path in changed.Where(file => file.TestProjects.Contains(project.Path, RepoPath.Comparer)).Select(file => file.File.Path))
        {
            if (!IsCSharp(path))
                return Whole(ReasonCodes.NotCSharp, path);
            // The provider gets one path in each line and removes the white space around it.
            if (path.Any(char.IsControl) || path != path.Trim())
                return Whole(ReasonCodes.PathNotSupported, path);
            if (ReadFile(path) is not { } file)
                return Whole(ReasonCodes.ClassNotCertain, path);
            if (file.HasPartialWord)
                return Whole(ReasonCodes.PartialType, path);
        }

        return null;
    }

    private async Task<ClassDecision> DecideAsync(
        CodeGraphAdapter provider,
        Project project,
        List<FileDecision> changed,
        Dictionary<string, IReadOnlyList<string>> affected,
        CancellationToken cancellationToken)
    {
        var classes = new SortedSet<string>(StringComparer.Ordinal);
        var others = OtherItems(project);
        foreach (var path in changed.Where(file => file.TestProjects.Contains(project.Path, RepoPath.Comparer)).Select(file => file.File.Path))
        {
            var tests = affected[path].Where(project.Items.Contains).ToHashSet(RepoPath.Comparer);
            if (tests.Count == 0)
                return new ClassDecision(project.Path, null, ReasonCodes.NoProviderTests, path);
            // The search stops at each file in a test folder, so it did not see who uses this one.
            if (affected[path].FirstOrDefault(file => !tests.Contains(file) && !others.Contains(file)) is { } support)
                return new ClassDecision(project.Path, null, ReasonCodes.SupportFileAffected, support);

            // A changed file of the test project itself is necessary, whatever the provider says.
            if (project.Items.Contains(path))
                tests.Add(path);
            foreach (var test in tests.Order(StringComparer.Ordinal))
            {
                var (names, isCertain) = await ReadTestClassesAsync(provider, project, test, cancellationToken).ConfigureAwait(false);
                if (!isCertain)
                    return new ClassDecision(project.Path, null, ReasonCodes.ClassNotCertain, test);
                if (names is null)
                    return new ClassDecision(project.Path, null, RepoPath.Comparer.Equals(test, path) ? ReasonCodes.SupportFileChanged : ReasonCodes.SupportFileAffected, test);
                classes.UnionWith(names);
            }
        }

        return ClassFilter.Create([.. classes]).Length > MaxFilterLength
            ? new ClassDecision(project.Path, null, ReasonCodes.FilterTooLong, null)
            : new ClassDecision(project.Path, [.. classes], null, null);
    }

    /// <summary>The items of the projects that this project does not refer to, also not through a different project.</summary>
    private HashSet<string> OtherItems(Project project)
    {
        var references = new HashSet<string>(RepoPath.Comparer) { project.Path };
        var next = new Queue<Project>([project]);
        while (next.TryDequeue(out var current))
        {
            foreach (var reference in graph.Projects.Where(other => current.References.Contains(other.Path, RepoPath.Comparer)))
            {
                if (references.Add(reference.Path))
                    next.Enqueue(reference);
            }
        }

        var items = graph.Projects.Where(other => !references.Contains(other.Path)).SelectMany(other => other.Items).ToHashSet(RepoPath.Comparer);
        items.ExceptWith(graph.Projects.Where(other => references.Contains(other.Path)).SelectMany(other => other.Items));
        return items;
    }

    private static bool IsInFolder(string path, string folder) => RepoPath.FoldersAbove(path).Contains(folder, RepoPath.Comparer);

    /// <summary>The names are null for a test support file, whose users the provider does not give.</summary>
    private async Task<(IReadOnlyList<string>? Names, bool IsCertain)> ReadTestClassesAsync(
        CodeGraphAdapter provider, Project project, string path, CancellationToken cancellationToken)
    {
        if (ReadFile(path)?.Types is not { } types)
            return (null, false);
        if (types.Count == 0 || types.Any(type => !type.IsConcreteTestClass))
            return (null, true);

        if (!_types.TryGetValue(project.Path, out var known))
            _types[project.Path] = known = await provider.ReadTypesAsync(project.Folder, cancellationToken).ConfigureAwait(false);
        var names = types.Select(type => type.Name).ToList();
        if (!known[path].Select(name => name.Replace("::", ".", StringComparison.Ordinal)).Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)))
            return (null, false);

        // A test class that a different file uses, for example as a base class, is also test support.
        var uses = ReadNames(project);
        return names.Any(name => uses.GetValueOrDefault(name[(name.LastIndexOf('.') + 1)..]) > 1) ? (null, true) : (names, true);
    }

    /// <summary>In how many files of the project each name is.</summary>
    private Dictionary<string, int> ReadNames(Project project)
    {
        if (_names.TryGetValue(project.Path, out var names))
            return names;

        names = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in project.Items.Where(IsCSharp).SelectMany(path => ReadFile(path)?.Names ?? new HashSet<string>()))
            names[name] = names.GetValueOrDefault(name) + 1;
        return _names[project.Path] = names;
    }

    private CSharpFile? ReadFile(string path)
    {
        if (_files.TryGetValue(path, out var file))
            return file;

        try
        {
            file = CSharpFile.Read(File.ReadAllText(RepoPath.ToFull(root, path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file = null;
        }

        return _files[path] = file;
    }

    private static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
