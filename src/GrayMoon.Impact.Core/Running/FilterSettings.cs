using System.Xml.Linq;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Running;

/// <summary>VSTest accepts TestCaseFilter from RunConfiguration. Use XML instead
/// of a huge command-line argument. Never silently replace project runsettings.</summary>
internal static class FilterSettings
{
    internal static async Task<string> CreateAsync(IProcessGate gate, string root, Project project,
        string? configuration, string filter, string temporaryDirectory, TimeSpan? timeout, CancellationToken token)
    {
        var projectPath = RepoPath.ToFull(root, project.Path);
        List<string> args = ["msbuild", projectPath, "-nologo", "-getProperty:RunSettingsFilePath"];
        if (configuration is not null) args.Add("-property:Configuration=" + configuration);
        var evaluated = await gate.RunAsync(DotnetCommand.Create(root, timeout ?? TimeSpan.FromMinutes(2), args), token)
            .ConfigureAwait(false);
        if (!evaluated.Succeeded || !evaluated.OutputComplete)
            throw new ImpactException(ImpactExitCode.BuildOrRunner, "Cannot resolve project runsettings for large filter.");
        if (!string.IsNullOrWhiteSpace(evaluated.Output))
            throw new ImpactException(ImpactExitCode.BuildOrRunner,
                "Large filters with project-configured runsettings are not yet supported; run the full project explicitly.");
        var path = Path.Combine(temporaryDirectory, "impact-filter.runsettings");
        new XDocument(new XElement("RunSettings", new XElement("RunConfiguration",
            new XElement("TestCaseFilter", filter)))).Save(path);
        return path;
    }
}
