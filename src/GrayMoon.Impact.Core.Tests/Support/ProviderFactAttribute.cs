using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Provider;

namespace GrayMoon.Impact.Core.Tests.Support;

/// <summary>
/// A test with the real CodeGraph in the supported version. GM_IMPACT_PROVIDER_PATH can give its folder, or else PATH.
/// A computer without this version skips the test. In CI, and with the variable, the test always starts.
/// </summary>
public sealed class ProviderFactAttribute : FactAttribute
{
    private static readonly string? Configured = Environment.GetEnvironmentVariable("GM_IMPACT_PROVIDER_PATH");

    private static readonly bool IsRequired = Configured is not null || Environment.GetEnvironmentVariable("CI") is { Length: > 0 };

    private static readonly Lazy<bool> IsInstalled = new(() =>
    {
        if (ProviderCommand.Find(SearchPath) is not { } command)
            return false;
        var result = new ProcessGate().RunAsync(command.Create(Path.GetTempPath(), TimeSpan.FromSeconds(60), "--version"), default).GetAwaiter().GetResult();
        return result.Output.Trim() == ProviderCommand.SupportedVersion;
    });

    public ProviderFactAttribute()
    {
        if (!IsRequired && !IsInstalled.Value)
            Skip = $"This test needs CodeGraph {ProviderCommand.SupportedVersion}. GM_IMPACT_PROVIDER_PATH can give its folder.";
    }

    public static string? SearchPath { get; } = Configured is null
        ? Environment.GetEnvironmentVariable("PATH")
        : Configured + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
}
