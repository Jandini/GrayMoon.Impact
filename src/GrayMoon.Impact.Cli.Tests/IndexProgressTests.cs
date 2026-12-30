using GrayMoon.Impact.Cli.Output;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Cli.Tests;

public sealed class IndexProgressTests
{
    private static CliEnvironment EnvironmentFor(TextWriter error, bool ci = false) =>
        new(TextWriter.Null, error, false, false, "", name => ci && name == "CI" ? "true" : null, new ProcessGate());

    [Fact]
    public void Displays_measured_progress_without_guessing_a_total()
    {
        var state = new IndexRecordingProgress(IndexRecordingPhase.RecordingTests)
        {
            Project = "src/Tests[1].csproj", ProjectCount = 3, ProjectNumber = 2,
            RecordedProjects = 1, RecordedMethods = 120, CasesStarted = 51, CasesCompleted = 50, CurrentTest = "Demo.Tests.Slow",
        };
        var text = IndexProgressDisplay.Render(state, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(4));
        Assert.Contains("1/3 projects processed", text);
        Assert.Contains("Project 2/3", text);
        Assert.Contains("50 test cases completed (collector events)", text);
        Assert.Contains("00:02:00", text);
        Assert.Contains("last completion 00:00:04 ago", text);
        Assert.Contains("Last reported active test: Demo.Tests.Slow", text);
        Assert.DoesNotContain("%", text);
        Assert.DoesNotContain("ETA", text);
    }

    [Fact]
    public async Task Plain_keeps_phase_messages_and_existing_diagnostics()
    {
        using var error = new StringWriter();
        var display = new IndexProgressDisplay(EnvironmentFor(error, ci: true), IndexProgressMode.Auto, true);
        var result = await display.TrackAsync((message, observe) =>
        {
            Assert.NotNull(observe);
            observe(new(IndexRecordingPhase.Building) { Project = "Tests.csproj", ProjectNumber = 1, ProjectCount = 1 });
            observe(new(IndexRecordingPhase.RecordingTests) { Project = "Tests.csproj", ProjectNumber = 1, ProjectCount = 1 });
            message("Recording timing Tests.csproj: total=123ms.");
            return Task.FromResult(42);
        });
        Assert.Equal(42, result);
        Assert.Contains("Building test project", error.ToString());
        Assert.Contains("Recording tests", error.ToString());
        Assert.Contains("Recording timing Tests.csproj: total=123ms.", error.ToString());
        Assert.DoesNotContain("\u001b", error.ToString());
    }

    [Fact]
    public async Task Disabled_progress_preserves_legacy_messages_without_enabling_telemetry()
    {
        using var error = new StringWriter();
        var display = new IndexProgressDisplay(EnvironmentFor(error), IndexProgressMode.None, false);
        await display.TrackAsync((message, observe) =>
        {
            Assert.Null(observe);
            message("Recording Tests.csproj");
            return Task.FromResult(0);
        });
        Assert.Equal("Recording Tests.csproj" + System.Environment.NewLine, error.ToString());
    }
}
