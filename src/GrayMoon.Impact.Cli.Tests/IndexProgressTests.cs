using GrayMoon.Impact.Cli.Output;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Processes;
using Spectre.Console;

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
    public void Live_frame_retains_completed_projects_and_uses_one_session_header()
    {
        using var error = new StringWriter();
        var display = new IndexProgressDisplay(EnvironmentFor(error), IndexProgressMode.Auto, true);
        display.Observe(new(IndexRecordingPhase.Building) { Project = "src/App.Tests.csproj", ProjectNumber = 1, ProjectCount = 2 });
        display.Observe(new(IndexRecordingPhase.RecordingTests) { Project = "src/Worker.Tests.csproj", ProjectNumber = 2, ProjectCount = 2,
            CasesCompleted = 21, CurrentTest = "Worker.Tests.Example[1]" });
        display.Observe(new(IndexRecordingPhase.ProjectCompleted) { Project = "src/App.Tests.csproj", ProjectNumber = 1, ProjectCount = 2,
            RecordedProjects = 1, RecordedMethods = 120, Detail = "120 methods" });
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(error),
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Interactive = InteractionSupport.No });
        console.Profile.Width = 120;
        console.Write(display.Dashboard());
        var text = error.ToString();
        Assert.Equal(1, text.Split("Dependency index", StringSplitOptions.None).Length - 1);
        Assert.Contains("App.Tests", text);
        Assert.Contains("Worker.Tests", text);
        Assert.Contains("Complete", text);
        Assert.Contains("21 completed", text);
        Assert.Contains("Example[1]", text);
        Assert.Contains("1/2 projects processed", text);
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
