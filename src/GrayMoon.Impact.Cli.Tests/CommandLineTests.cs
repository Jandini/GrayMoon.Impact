using System.Text.Json;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Cli.Tests;

public sealed class CommandLineTests : IDisposable
{
    private readonly GitFixture _git = new();

    public void Dispose() => _git.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("run --unknown")]
    [InlineData("run --all --base HEAD")]
    [InlineData("run --all --shadow")]
    [InlineData("run --shadow --dry-run")]
    [InlineData("analyze --shadow")]
    [InlineData("run --head HEAD")]
    [InlineData("run --merge-base")]
    [InlineData("analyze --head HEAD")]
    [InlineData("analyze --merge-base")]
    [InlineData("run --quiet --verbose")]
    [InlineData("analyze -q -v")]
    [InlineData("analyze --all")]
    [InlineData("analyze --dry-run")]
    [InlineData("run --level method")]
    [InlineData("run --all --level class")]
    [InlineData("run --format xml")]
    [InlineData("run --timeout 5")]
    [InlineData("run --timeout 0s")]
    [InlineData("run --timeout -5s")]
    [InlineData("run --timeout 31536000h")]
    [InlineData("run --base")]
    public async Task An_incorrect_command_line_writes_only_to_stderr_and_starts_nothing(string line)
    {
        var cli = new CliFixture(_git.Root) { Gate = new ClosedGate() };

        var (exitCode, output, error) = await cli.RunAsync([.. line.Split(' ', StringSplitOptions.RemoveEmptyEntries), .. line.Contains("--format") || line.Length < 8 ? Array.Empty<string>() : ["--format", "json"]]);

        Assert.Equal(2, exitCode);
        Assert.Empty(output);
        Assert.NotEmpty(error);
    }

    [Fact]
    public async Task In_ci_a_run_without_a_change_needs_a_base()
    {
        _git.Commit();
        var cli = new CliFixture(_git.Root) { Variables = { ["CI"] = "true" } };

        var without = await cli.RunAsync(["run", "--format", "json"]);
        var with = await cli.RunAsync(["run", "--base", "HEAD"]);

        Assert.Equal((2, ""), (without.ExitCode, without.Out));
        Assert.Contains("--base", without.Error);
        Assert.Equal(0, with.ExitCode);
        Assert.Contains("There is no change. No test started.", with.Out);
    }

    [Theory]
    [InlineData("@{upstream}")]
    [InlineData("@file")]
    public async Task A_revision_with_an_at_sign_is_not_a_file(string revision)
    {
        _git.Write("file", "HEAD");
        _git.Write("{upstream}", "HEAD");
        _git.Commit();

        var (exitCode, output, _) = await new CliFixture(_git.Root).RunAsync(["analyze", "--base", revision]);

        Assert.Equal(3, exitCode);
        Assert.Contains(revision, output);
    }

    [Fact]
    public async Task Finds_the_root_from_a_relative_path()
    {
        _git.Write("sub/a.txt", "");
        _git.Commit();
        _git.Write("README.md", "");

        var (exitCode, output, _) = await new CliFixture(_git.Outside).RunAsync(["analyze", "--path", "repo/sub", "--format", "json"]);

        Assert.Equal(0, exitCode);
        Assert.Equal("noAffectedTests", JsonDocument.Parse(output).RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Json_is_complete_after_a_missing_prerequisite_and_a_cancellation()
    {
        var missing = await new CliFixture(_git.Outside).RunAsync(["run", "--format", "json"]);
        var cancelled = await new CliFixture(_git.Root).RunAsync(["run", "--format", "json"], new CancellationToken(canceled: true));

        foreach (var (result, code, outcome) in new[] { (missing, 3, "prerequisiteMissing"), (cancelled, 130, "cancelled") })
        {
            var document = JsonDocument.Parse(result.Out).RootElement;
            Assert.Equal(code, result.ExitCode);
            Assert.Equal(code, document.GetProperty("exitCode").GetInt32());
            Assert.Equal(outcome, document.GetProperty("outcome").GetString());
            Assert.Equal(1, document.GetProperty("diagnostics").GetArrayLength());
        }
    }

    [Fact]
    public async Task Shows_its_version_and_help()
    {
        var cli = new CliFixture(_git.Root) { Gate = new ClosedGate() };

        Assert.Equal((0, CliApplication.Version + Environment.NewLine, ""), await cli.RunAsync(["--version"]));
        var help = (await cli.RunAsync(["run", "--help"])).Out;
        Assert.Contains("--timeout", help);
        Assert.DoesNotContain("--level", help);
        var indexHelp = (await cli.RunAsync(["index", "--help"])).Out;
        Assert.Contains("--progress", indexHelp);
        Assert.Contains("--no-progress", indexHelp);
        Assert.Contains("--resume", indexHelp);
        Assert.Contains("--timeout", indexHelp);
        Assert.Contains("--jobs", indexHelp);
        Assert.Equal(2, (await cli.RunAsync(["index", "--jobs", "0"])).ExitCode);
        var invalid = await cli.RunAsync(["index", "--progress", "unknown"]);
        Assert.Equal(2, invalid.ExitCode);
        Assert.Empty(invalid.Out);
    }

    private sealed class ClosedGate : IProcessGate
    {
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"{request.Program} must not start.");
    }
}
