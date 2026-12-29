using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Processes;

/// <summary>Uses Git and its shell as real child programs. They exist wherever the tool can run.</summary>
public sealed class ProcessGateTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ProcessGate _gate = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>Runs a shell script through a Git alias, which gives a shell on each platform.</summary>
    private ProcessRequest Shell(string script) =>
        new("git", ["-c", $"alias.x=!{script}", "x"], _folder.Path);

    [Fact]
    public async Task Returns_the_output_and_the_exit_code()
    {
        var result = await _gate.RunAsync(Shell("echo out; echo err >&2; exit 7"), default);

        Assert.Equal(7, result.ExitCode);
        Assert.Equal("out", result.Output.Trim());
        Assert.Contains("err", result.Error);
        Assert.True(result.OutputComplete);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Passes_each_argument_as_one_value()
    {
        const string value = "a b\"c' $HOME & echo;*";

        var result = await _gate.RunAsync(new("git", ["-c", $"user.name={value}", "config", "user.name"], _folder.Path), default);

        Assert.Equal(value, result.Output.TrimEnd('\n'));
    }

    [Fact]
    public async Task Sends_input_and_reads_text_as_utf8()
    {
        var result = await _gate.RunAsync(Shell("cat") with { StandardInput = "zażółć\n" }, default);

        Assert.Equal("zażółć\n", result.Output);
    }

    [Fact]
    public async Task Sets_and_removes_variables()
    {
        var request = Shell("echo \"[$GMI_SET][$HOME]\"") with
        {
            Environment = new Dictionary<string, string?> { ["GMI_SET"] = "yes", ["PATHEXT"] = null },
        };

        var result = await _gate.RunAsync(request, default);

        Assert.StartsWith("[yes]", result.Output);
    }

    [Fact]
    public async Task Reads_both_pipes_at_the_same_time()
    {
        // More than a pipe buffer on each pipe. A reader that takes them in turn never ends.
        const string script = "i=0; while [ $i -lt 4000 ]; do echo 0123456789012345678901234567890123456789; echo 0123456789012345678901234567890123456789 >&2; i=$((i+1)); done";

        var result = await _gate.RunAsync(Shell(script) with { Timeout = TimeSpan.FromSeconds(60) }, default);

        Assert.True(result.Succeeded);
        Assert.Equal(4000 * 41, result.Output.Length);
        Assert.Equal(4000 * 41, result.Error.Length);
    }

    [Fact]
    public async Task Marks_output_over_the_limit_as_not_complete()
    {
        var result = await new ProcessGate(maxOutput: 10).RunAsync(Shell("echo 0123456789abcdef"), default);

        Assert.Equal("0123456789", result.Output);
        Assert.False(result.OutputComplete);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task An_operation_can_set_a_smaller_output_limit()
    {
        var result = await _gate.RunAsync(Shell("echo 0123456789") with { OutputLimit = 5 }, default);

        Assert.Equal("01234", result.Output);
        Assert.False(result.OutputComplete);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_missing_program_is_a_missing_prerequisite()
    {
        var error = await Assert.ThrowsAsync<ImpactException>(
            () => _gate.RunAsync(new("gmi-no-such-program", [], _folder.Path), default));

        Assert.Equal(ImpactExitCode.Prerequisite, error.ExitCode);
    }

    [Fact]
    public void Does_not_find_a_program_in_the_current_or_a_relative_folder()
    {
        var name = OperatingSystem.IsWindows() ? "tool.exe" : "tool";
        var path = _folder.Write(name, "");

        Assert.Null(ProgramLocator.Find("tool", "." + Path.PathSeparator + "bin"));
        Assert.Equal(path, ProgramLocator.Find("tool", "." + Path.PathSeparator + _folder.Path));
    }
}
