using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrayMoon.Impact.Cli.Output;

/// <summary>
/// The result of a command. "json" writes this document, and the other formats show it, so each format has the same
/// plan, outcome and exit code. A new property is compatible. A removed or changed one needs a new schema version.
/// </summary>
internal sealed record ReportDocument
{
    public int SchemaVersion { get; init; } = 1;

    public required string ToolVersion { get; init; }

    public required string Command { get; init; }

    public required string Outcome { get; init; }

    public required int ExitCode { get; init; }

    public string Level { get; init; } = "project";

    public ComparisonDocument? Comparison { get; init; }

    public ScopeDocument? ProjectScope { get; init; }

    public IReadOnlyList<ChangedFileDocument> ChangedFiles { get; init; } = [];

    /// <summary>The plan contains all test projects of the project scope.</summary>
    public bool FullSuite { get; init; }

    /// <summary>Why the plan contains the full suite.</summary>
    public IReadOnlyList<ReasonDocument> Reasons { get; init; } = [];

    /// <summary>The test projects of the plan.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];

    /// <summary>The provider with its version, for example "codegraph 1.6.7", or null when the tool did not use it.</summary>
    public string? Provider { get; init; }

    /// <summary>Null at the project level.</summary>
    public ClassLevelDocument? ClassLevel { get; init; }

    public ExecutionDocument? Execution { get; init; }

    /// <summary>Only for "doctor".</summary>
    public IReadOnlyList<CheckDocument>? Checks { get; init; }

    public IReadOnlyList<DiagnosticDocument> Diagnostics { get; init; } = [];

    public required TimingsDocument TimingsMs { get; init; }

    /// <summary>The output of each "dotnet test", only for --verbose.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> RunOutputs { get; init; } = [];
}

/// <param name="Target">"workingTree" or "commit".</param>
/// <param name="Head">The commit of HEAD, which is also the target when it is a commit.</param>
internal sealed record ComparisonDocument(string Base, string Head, string Target, bool MergeBase);

internal sealed record ScopeDocument(string? Solution, int Projects, int TestProjects, int OtherProjects);

/// <param name="Change">"added", "modified" or "deleted".</param>
/// <param name="Effect">"tests", "noTests", "inert" or "fullSuite".</param>
internal sealed record ChangedFileDocument(
    string Path, string Change, string Effect, string? Reason, IReadOnlyList<string> Owners, IReadOnlyList<string> TestProjects);

/// <param name="IndexUpdated">The command changed the provider index of the repository.</param>
/// <param name="Message">Why the provider gave no answer, or null.</param>
/// <param name="Projects">One entry for each project of the plan.</param>
internal sealed record ClassLevelDocument(bool Experimental, bool IndexUpdated, string? Message, IReadOnlyList<ProjectClassesDocument> Projects);

/// <param name="Classes">The classes of the plan, or null for the whole project.</param>
/// <param name="Reason">Why the plan has the whole project, or null.</param>
/// <param name="ReasonPath">The file that is the reason, or null.</param>
internal sealed record ProjectClassesDocument(string Project, IReadOnlyList<string>? Classes, string? Reason, string? ReasonPath);

internal sealed record ReasonDocument(string Code, string? Path);

/// <param name="Counts">The sum of all projects, or null when no project gave a count.</param>
/// <param name="MissedTests">The failed tests of a shadow run that are not in the plan, or null without a shadow run.</param>
internal sealed record ExecutionDocument(CountsDocument? Counts, IReadOnlyList<MissedTestDocument>? MissedTests, IReadOnlyList<ProjectRunDocument> Projects);

internal sealed record MissedTestDocument(string Project, string? ClassName, string Name);

internal sealed record CountsDocument(int Total, int Passed, int Failed, int Skipped);

/// <param name="InPlan">False only in a shadow run.</param>
internal sealed record ProjectRunDocument(
    string Path, bool InPlan, string Status, int? ExitCode, CountsDocument? Counts, IReadOnlyList<FailedTestDocument> FailedTests, string? Message, long DurationMs);

/// <param name="Verdict">"included", "missed" or "unknown", or null without a shadow run.</param>
internal sealed record FailedTestDocument(string Name, string? ClassName, string? Message, string? Verdict);

/// <param name="Status">"ok", "note", "warning" or "failed".</param>
internal sealed record CheckDocument(string Name, string Status, string Message);

/// <param name="Severity">"warning" or "error".</param>
internal sealed record DiagnosticDocument(string Severity, string? Code, string? Path, string Message);

internal sealed record TimingsDocument(long Analysis, long? Tests);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ReportDocument))]
internal sealed partial class ReportJsonContext : JsonSerializerContext;
