using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Processes;
using static GrayMoon.Impact.Core.Tests.Support.Projects;

namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>A repository where App refers to Core, Link has linked files of Core, and each of them has a test project.</summary>
public sealed class AnalysisFixture : IDisposable
{
    public AnalysisFixture()
    {
        Git.Write(".gitignore", "obj/\nbin/\n");
        Git.Write("README.md", "text");
        Git.Write("core/Core.csproj", Library());
        Git.Write("core/Number.cs", "public static class Number { public static int One => 1; }");
        Git.Write("core/Extra.cs", "public static partial class Extra { public static int Two => 2; }");
        Git.Write("app/App.csproj", Library(Reference("../core/Core.csproj")));
        Git.Write("app/App.cs", "public static class App { public static int Sum => Number.One + 1; }");
        Git.Write("link/Link.csproj", Library("""<Compile Include="../core/*.cs" LinkBase="core" />"""));
        AddTests("core.tests", "../core/Core.csproj", "Number.One == 1");
        AddTests("app.tests", "../app/App.csproj", "App.Sum == 2");
        AddTests("link.tests", "../link/Link.csproj", "Number.One + Extra.Two == 3");
        Git.Commit();
    }

    public void AddTests(string folder, string reference, string condition)
    {
        Git.Write($"{folder}/{folder}.csproj", Library(XunitOnVsTest + Reference(reference)));
        Git.Write($"{folder}/T.cs", $"public class T {{ [Xunit.Fact] public void Holds() => Xunit.Assert.True({condition}); }}");
    }

    public GitFixture Git { get; } = new();

    public Task<AnalysisResult> AnalyzeAsync(IProcessGate? gate = null, bool all = false, string? solution = null) =>
        new ImpactAnalyzer(gate ?? new ProcessGate()).AnalyzeAsync(
            new AnalysisRequest(Git.Root) { All = all, Solution = solution is null ? null : Path.Combine(Git.Root, solution) },
            default);

    public static string Names(AnalysisResult result) => string.Join(' ', result.Plan.Projects.Select(project => project.Folder));

    public void Dispose() => Git.Dispose();
}
