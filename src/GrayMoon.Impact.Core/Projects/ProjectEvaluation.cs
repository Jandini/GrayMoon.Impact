using System.Text.Json;

namespace GrayMoon.Impact.Core.Projects;

/// <summary>What MSBuild says about one project and one target framework, without a build.</summary>
internal sealed record ProjectEvaluation(
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<string> References,
    IReadOnlyList<string> Packages)
{
    public static readonly string[] PropertyNames =
    [
        "TargetFramework", "TargetFrameworks", "IsTestProject", "IsTestingPlatformApplication",
        "TestingPlatformDotnetTestSupport", "ProjectAssetsFile",
    ];

    /// <summary>The items that make a file a part of a project.</summary>
    public static readonly string[] FileItemNames =
        ["Compile", "Content", "None", "EmbeddedResource", "AdditionalFiles", "Page", "Protobuf"];

    private const string ReferenceItem = "ProjectReference";
    private const string PackageItem = "PackageReference";

    private static readonly string[] TestPackages = ["Microsoft.NET.Test.Sdk", "xunit.v3"];

    public static IEnumerable<string> Arguments { get; } =
    [
        "-nologo",
        "-getProperty:" + string.Join(',', PropertyNames),
        "-getItem:" + string.Join(',', [.. FileItemNames, ReferenceItem, PackageItem]),
    ];

    public IReadOnlyList<string> TargetFrameworks =>
        [.. Properties["TargetFrameworks"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool IsTestProject => IsTrue("IsTestProject");

    public bool IsMtpApplication => IsTrue("IsTestingPlatformApplication");

    public bool SelectsMtp => IsTrue("TestingPlatformDotnetTestSupport");

    public bool HasTestPackage => Packages.Any(package => TestPackages.Contains(package, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// False also when the project names a test package, but nothing of that package is active. The restore is then
    /// older than the package reference. A project without an assets file does not use a restore.
    /// </summary>
    public bool IsRestored =>
        Properties["ProjectAssetsFile"].Length == 0 || (File.Exists(Properties["ProjectAssetsFile"]) && !TestPackageIsNotActive);

    private bool TestPackageIsNotActive => HasTestPackage && Properties["IsTestProject"].Length == 0 && !IsMtpApplication;

    public static ProjectEvaluation Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var properties = document.RootElement.GetProperty("Properties");
        var items = document.RootElement.GetProperty("Items");

        return new ProjectEvaluation(
            PropertyNames.ToDictionary(name => name, name => properties.GetProperty(name).GetString()!.Trim()),
            [.. FileItemNames.SelectMany(name => Read(items, name, "FullPath"))],
            Read(items, "Compile", "FullPath"),
            Read(items, ReferenceItem, "FullPath"),
            Read(items, PackageItem, "Identity"));
    }

    private static List<string> Read(JsonElement items, string name, string value) =>
        [.. items.GetProperty(name).EnumerateArray().Select(item => item.GetProperty(value).GetString()!)];

    private bool IsTrue(string name) => Properties[name].Equals("true", StringComparison.OrdinalIgnoreCase);
}
