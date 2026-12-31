using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using GrayMoon.Impact.Cli.Output;

namespace GrayMoon.Impact.Cli;

internal enum OutputFormat
{
    Auto,
    Rich,
    Plain,
    Json,
}

/// <summary>The options that the commands share.</summary>
internal sealed class CliOptions
{
    public Option<string?> Path { get; } = new("--path") { Description = "A folder in the repository. The default is the current folder.", HelpName = "folder" };

    public Option<string?> Solution { get; } = new("--solution") { Description = "Use only the projects of this solution file, and the projects they refer to.", HelpName = "file" };

    public Option<string?> Configuration { get; } = new("--configuration", "-c") { Description = "The build configuration, for example Release.", HelpName = "name" };

    public Option<string?> Base { get; } = new("--base") { Description = "Compare with this commit. The default is HEAD.", HelpName = "revision" };

    public Option<string?> Head { get; } = new("--head") { Description = "Compare the base with this commit. The working tree must be at this commit, without changes.", HelpName = "revision" };

    public Option<bool> MergeBase { get; } = new("--merge-base") { Description = "Compare with the merge base of the base and the target." };

    public Option<OutputFormat> Format { get; } = new("--format") { Description = "The output format. 'auto' uses 'rich' in a terminal, and 'plain' in CI or for a file.", HelpName = "auto|rich|plain|json", CustomParser = ParseFormat, DefaultValueFactory = _ => OutputFormat.Auto };

    public Option<IndexProgressMode> IndexProgress { get; } = new("--progress")
    {
        Description = "Recording progress: auto (interactive terminal), plain (log lines), or none (existing summary messages only).",
        HelpName = "auto|plain|none", DefaultValueFactory = _ => IndexProgressMode.Auto,
        CustomParser = result => result.Tokens[0].Value.ToLowerInvariant() switch
        {
            "auto" => IndexProgressMode.Auto, "plain" => IndexProgressMode.Plain, "none" => IndexProgressMode.None,
            _ => InvalidProgress(result),
        },
    };

    private static IndexProgressMode InvalidProgress(ArgumentResult result)
    {
        result.AddError("Progress must be auto, plain or none.");
        return IndexProgressMode.Auto;
    }

    public Option<bool> Resume { get; } = new("--resume") { Description = "Reuse complete project checkpoints for the same clean recording inputs. External test data must be unchanged." };

    public Option<int> Jobs { get; } = new("--jobs") { Description = "Maximum concurrent testhosts after serial preparation (1–16). Opt in only for externally isolated test suites.", DefaultValueFactory = _ => 1 };

    public Option<bool> NoProgress { get; } = new("--no-progress") { Description = "Disable live recording progress (same as --progress none)." };

    public Option<bool> Quiet { get; } = new("--quiet", "-q") { Description = "Show only the comparison, the reasons, the warnings, the failures and the result." };

    public Option<bool> Verbose { get; } = new("--verbose", "-v") { Description = "Also show the owners of each file and the output of 'dotnet test'." };

    public Option<bool> NoColor { get; } = new("--no-color") { Description = "Show no colors." };

    public Option<bool> ExperimentalTestSelection { get; } = new("--experimental-test-selection") { Description = "Opt in to provisional IL-based individual test selection. Builds an isolated baseline and uses conservative project fallback. Run the full suite before merging." };

    public Option<bool> Indexed { get; } = new("--indexed") { Description = "Use the experimental recorded dependency index. A normal indexed run records selected tests once and maintains the local generation; --all records a full baseline." };

    public Option<bool> All { get; } = new("--all") { Description = "Run the full suite. This needs no base." };

    public Option<bool> Shadow { get; } = new("--shadow") { Description = "Run the full suite and list each failed test that is not in the plan. This measures the selection and saves no time." };

    public Option<bool> DryRun { get; } = new("--dry-run") { Description = "Show the plan of the run and start no test. This can restore projects." };

    public Option<TimeSpan?> Timeout { get; } = new("--timeout") { Description = "The time limit for each test project, for example 90s, 10m or 1h. The default is no limit.", HelpName = "time", CustomParser = ParseTime };

    public void AddTo(Command command, params Option[] options)
    {
        foreach (var option in options)
            command.Options.Add(option);
        command.Validators.Add(Validate);
    }

    private void Validate(CommandResult command)
    {
        bool Has(Option option) => command.GetResult(option) is { Implicit: false };

        if (Has(Jobs) && command.GetValue(Jobs) is < 1 or > 16)
            command.AddError("--jobs must be between 1 and 16.");

        if (Has(All) && Has(Base))
            command.AddError("The options --all and --base cannot be used together.");
        if (Has(All) && Has(Shadow))
            command.AddError("The options --all and --shadow cannot be used together.");
        if (Has(Shadow) && Has(DryRun))
            command.AddError("The options --shadow and --dry-run cannot be used together.");
        if (Has(Head) && !Has(Base))
            command.AddError("The option --head needs --base.");
        if (Has(MergeBase) && !Has(Base))
            command.AddError("The option --merge-base needs --base.");
        if (Has(Quiet) && Has(Verbose))
            command.AddError("The options --quiet and --verbose cannot be used together.");
    }

    private static OutputFormat ParseFormat(ArgumentResult result)
    {
        switch (result.Tokens[0].Value.ToLowerInvariant())
        {
            case "auto": return OutputFormat.Auto;
            case "rich": return OutputFormat.Rich;
            case "plain": return OutputFormat.Plain;
            case "json": return OutputFormat.Json;
            default:
                result.AddError($"The format '{result.Tokens[0].Value}' does not exist. Use auto, rich, plain or json.");
                return default;
        }
    }

    private static TimeSpan? ParseTime(ArgumentResult result)
    {
        var text = result.Tokens[0].Value;
        var factor = text.Length == 0 ? 0 : text[^1] switch { 's' => 1, 'm' => 60, 'h' => 3600, _ => 0 };
        // A timer of .NET ends at about 49 days, and a longer limit is no limit.
        if (factor > 0 && int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && (long)number * factor <= 30 * 24 * 3600)
            return TimeSpan.FromSeconds((long)number * factor);

        result.AddError($"The time '{text}' is not correct. Use a number with s, m or h, for example 90s, 10m or 1h.");
        return null;
    }
}
