namespace GrayMoon.Impact.Core.Selection;

/// <summary>What the class level decided for one planned project.</summary>
/// <param name="Project">The path of the project.</param>
/// <param name="Classes">The full names of the classes to start, or null for the whole project.</param>
/// <param name="ReasonCode">Why the plan has the whole project, or null.</param>
/// <param name="Path">The file that is the reason, or null when no single file is.</param>
public sealed record ClassDecision(string Project, IReadOnlyList<string>? Classes, string? ReasonCode, string? Path);

/// <param name="ProviderVersion">Null when the version is not known.</param>
/// <param name="IndexUpdated">The tool changed the provider index.</param>
/// <param name="ProviderMessage">Why the provider gave no answer, or null.</param>
/// <param name="Decisions">One decision for each planned project, in the order of the plan.</param>
public sealed record ClassPlan(string? ProviderVersion, bool IndexUpdated, string? ProviderMessage, IReadOnlyList<ClassDecision> Decisions);
