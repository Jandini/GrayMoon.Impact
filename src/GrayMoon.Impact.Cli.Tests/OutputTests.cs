using System.Text.Json;
using System.Text.RegularExpressions;
using GrayMoon.Impact.Cli.Output;
using GrayMoon.Impact.Core;
using GrayMoon.Impact.Core.Analysis;
using GrayMoon.Impact.Core.Git;
using GrayMoon.Impact.Core.Processes;
using GrayMoon.Impact.Core.Projects;
using GrayMoon.Impact.Core.Running;
using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Cli.Tests;

/// <summary>GI-50 to GI-57 with one report that has each kind of content, also text that attacks the terminal.</summary>
public sealed partial class OutputTests
{
    private const string Escape = "\u001b[31mred\u001b[0m\u0007\u202e";

    private static readonly ReportDocument Document = ReportDocumentFactory.Create("run", CreateReport());

    private static ImpactReport CreateReport()
    {
        var test = new Project("t/T.csproj", new HashSet<string>(), [], IsTestProject: true, UsesMtp: false);
        var other = test with { Path = "u/U.csproj" };
        var file = new ChangedFile($"a{Escape}[bold].cs", ChangeKind.Modified);
        var changes = new ChangeSet(new Comparison("base1", "head1", TargetIsWorkingTree: true, UsesMergeBase: true), [file], []);
        var plan = new TestPlan(true, [new(ReasonCodes.NoOwner, file.Path)], [test, other], [new(file, FileEffect.FullSuite, [], [], ReasonCodes.NoOwner)]);
        return new ImpactReport(
            new ImpactRequest(ImpactMode.Run, new AnalysisRequest("/repo") { Solution = Path.GetFullPath("/repo/All.slnx") }),
            ImpactOutcome.BuildOrRunnerFailed,
            ImpactExitCode.BuildOrRunner,
            new AnalysisResult(Path.GetFullPath("/repo"), changes, new ProjectGraph([test, other], ["o/O.csproj"], []), plan, [new(WarningCodes.ReferenceNotFound, "t/T.csproj", "gone")]),
            [
                new ProjectRun("t/T.csproj", ProjectRunStatus.TestsFailed, 1, new TestCounts(3, 1, 1, 1), [new("N.T.F", "N.T", TestResultStatus.Failed, $"line 1{Escape}\r\nline 2")], null, TimeSpan.FromSeconds(1.25), "text of dotnet"),
                new ProjectRun("u/U.csproj", ProjectRunStatus.BuildFailed, 1, null, [], "error CS0029: no", TimeSpan.FromSeconds(2), ""),
            ],
            null,
            TimeSpan.FromMilliseconds(1500),
            TimeSpan.FromSeconds(4));
    }

    private static string Render(OutputFormat format, bool quiet = false, bool verbose = false, bool noColor = false, ReportDocument? document = null)
    {
        using var writer = new StringWriter();
        var environment = new CliEnvironment(writer, TextWriter.Null, false, false, "", _ => null, new ProcessGate());
        new CliOutput(environment, format, quiet, verbose, noColor).Write(document ?? Document);
        return writer.ToString().ReplaceLineEndings("\n");
    }

    [Fact]
    public void Plain_text_has_the_comparison_the_plan_the_failures_and_the_result()
    {
        var expected = $"""
            gm-impact {CliApplication.Version} run
            Base:   base1 (merge base)
            Target: working tree at head1
            Level:  project
            Scope:  2 projects with 2 test projects of All.slnx, and 1 other projects that are not in it

            Changed files: 1
              modified ared[bold].cs: selects the full suite (no-owner)

            The plan has the full suite, because:
              no-owner: ared[bold].cs

            Plan: 2 of 2 test projects
              t/T.csproj
              u/U.csproj

            Tests
              TESTS FAILED t/T.csproj (3 tests: 1 passed, 1 failed, 1 skipped) in 1.3 s
                FAILED N.T.F
                  line 1red
                  line 2
              BUILD FAILED u/U.csproj in 2.0 s
                error CS0029: no

            Warnings: 1
              reference-not-found t/T.csproj: gone

            Result: A restore, a build or the runner failed. 3 tests: 1 passed, 1 failed, 1 skipped.

            """.ReplaceLineEndings("\n");

        Assert.Equal(expected, Render(OutputFormat.Plain));
        Assert.All(expected, character => Assert.True(character == '\n' || character is >= ' ' and <= '~'));
    }

    [Fact]
    public void Rich_has_the_same_text_and_no_color_removes_only_the_colors()
    {
        var plain = Render(OutputFormat.Plain);
        var rich = Render(OutputFormat.Rich);
        var noColor = Render(OutputFormat.Rich, noColor: true);

        Assert.Contains("\u001b[", rich);
        Assert.Equal(plain, Sequence().Replace(rich, ""));
        Assert.Equal(plain, Sequence().Replace(noColor, ""));
        Assert.DoesNotContain("\u001b[3", noColor);
        Assert.DoesNotContain("\u001b[9", noColor);
    }

    [Fact]
    public void Quiet_keeps_the_comparison_the_reasons_the_warnings_and_the_failures()
    {
        var quiet = Render(OutputFormat.Plain, quiet: true);

        foreach (var text in new[] { "base1", "head1", "Level:  project", "no-owner", "reference-not-found", "N.T.F", "BUILD FAILED", "Result:" })
            Assert.Contains(text, quiet);
        Assert.DoesNotContain("Changed files", quiet);
        Assert.DoesNotContain("Plan:", quiet);
        Assert.Contains("text of dotnet", Render(OutputFormat.Plain, verbose: true));
    }

    [Fact]
    public void Json_has_the_documented_fields_and_the_same_content()
    {
        var root = JsonDocument.Parse(Render(OutputFormat.Json)).RootElement;

        Assert.Equal(
            ["schemaVersion", "toolVersion", "command", "outcome", "exitCode", "level", "comparison", "projectScope", "changedFiles", "fullSuite", "reasons", "projects", "provider", "classLevel", "execution", "checks", "diagnostics", "timingsMs"],
            root.EnumerateObject().Select(property => property.Name));
        Assert.Equal(4, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("buildOrRunnerFailed", root.GetProperty("outcome").GetString());
        Assert.Equal("ared[bold].cs", root.GetProperty("changedFiles")[0].GetProperty("path").GetString());
        var runs = root.GetProperty("execution").GetProperty("projects");
        Assert.Equal("line 1red\nline 2", runs[0].GetProperty("failedTests")[0].GetProperty("message").GetString());
        // No result file gave a count for the failed build.
        Assert.Equal(JsonValueKind.Null, runs[1].GetProperty("counts").ValueKind);
        Assert.Equal(3, root.GetProperty("execution").GetProperty("counts").GetProperty("total").GetInt32());
    }

    [Fact]
    public void Each_format_shows_each_missed_test_of_a_shadow_run()
    {
        var report = CreateReport();
        var tests = new TestResult[] { new("N.T.F", "N.T", TestResultStatus.Failed, null), new("G", null, TestResultStatus.Failed, null) };
        report = report with
        {
            Request = report.Request with { Mode = ImpactMode.Shadow },
            Analysis = report.Analysis! with { Plan = report.Analysis.Plan with { Projects = [report.Analysis.Plan.Projects[1]] } },
            Runs = [report.Runs![0] with { Tests = tests }, report.Runs[1] with { Tests = [tests[0]] }],
        };
        var document = ReportDocumentFactory.Create("run", report);

        foreach (var (format, quiet) in new[] { (OutputFormat.Plain, false), (OutputFormat.Plain, true), (OutputFormat.Rich, true) })
        {
            var text = Render(format, quiet, document: document);
            Assert.Contains("Shadow run: 3 failed tests: 1 included, 1 missed, 1 unknown", text);
            Assert.Contains("MISSED t/T.csproj: N.T.F", text);
        }

        var execution = JsonDocument.Parse(Render(OutputFormat.Json, document: document)).RootElement.GetProperty("execution");
        Assert.Equal("N.T.F", Assert.Single(execution.GetProperty("missedTests").EnumerateArray()).GetProperty("name").GetString());
        Assert.False(execution.GetProperty("projects")[0].GetProperty("inPlan").GetBoolean());
        Assert.DoesNotContain("Shadow", Render(OutputFormat.Plain));
    }

    [Fact]
    public void The_class_level_is_experimental_in_each_format_and_names_each_whole_project()
    {
        var report = CreateReport();
        var tests = new TestResult[] { new("N.A.F", "N.A", TestResultStatus.Failed, null), new("N.B.F", "N.B", TestResultStatus.Failed, null) };
        report = report with
        {
            Request = report.Request with { Mode = ImpactMode.Shadow, Analysis = report.Request.Analysis with { ClassLevel = true } },
            Analysis = report.Analysis! with
            {
                Plan = report.Analysis.Plan with
                {
                    Classes = new ClassPlan("1.6.7", true, "text of the provider", [new("t/T.csproj", ["N.A"], null, null), new("u/U.csproj", null, ReasonCodes.NotCSharp, "a.json")]),
                },
            },
            Runs = [report.Runs![0] with { Tests = tests }, report.Runs[1] with { Tests = tests }],
        };
        var document = ReportDocumentFactory.Create("run", report);
        var plain = Render(OutputFormat.Plain, document: document);
        var level = JsonDocument.Parse(Render(OutputFormat.Json, document: document)).RootElement;

        foreach (var text in new[] { plain, Render(OutputFormat.Plain, quiet: true, document: document), Render(OutputFormat.Rich, noColor: true, document: document) })
        {
            Assert.Contains("Level:  class (experimental)", text);
            Assert.Contains("can miss an affected test", text);
            Assert.Contains("codegraph 1.6.7. The command updated the provider index", text);
            Assert.Contains("No class selection: text of the provider", text);
            Assert.Contains("4 failed tests: 3 included, 1 missed", text);
            Assert.Contains("MISSED t/T.csproj: N.B.F", text);
        }

        Assert.Contains("  t/T.csproj: 1 classes\n  u/U.csproj: whole project (not-csharp: a.json)\n", plain);
        Assert.Contains("    N.A\n", Render(OutputFormat.Plain, verbose: true, document: document));
        Assert.Equal(("class", "codegraph 1.6.7"), (level.GetProperty("level").GetString(), level.GetProperty("provider").GetString()));
        Assert.True(level.GetProperty("classLevel").GetProperty("experimental").GetBoolean());
        Assert.Equal("not-csharp", level.GetProperty("classLevel").GetProperty("projects")[1].GetProperty("reason").GetString());
    }

    [Fact]
    public void A_shadow_run_without_a_missed_test_does_not_claim_a_proof()
    {
        var report = CreateReport();
        report = report with
        {
            Request = report.Request with { Mode = ImpactMode.Shadow },
            Outcome = ImpactOutcome.Passed,
            Runs = [report.Runs![0] with { Status = ProjectRunStatus.Passed, Tests = [] }],
        };

        Assert.Contains("This does not prove that the selection is complete.", Render(OutputFormat.Plain, quiet: true, document: ReportDocumentFactory.Create("run", report)));
    }

    [Theory]
    [InlineData("a\tb", "a    b")]
    [InlineData("a\u001b]0;title\u0007b", "ab")]
    [InlineData("a\u001b]8;;http://x\u001b\\b", "ab")]
    [InlineData("a\u009b31mb", "a31mb")]
    [InlineData("a\r\nb", "ab")]
    [InlineData("\u017c\u00f3", "\u017c\u00f3")]
    public void Removes_control_characters(string text, string expected) => Assert.Equal(expected, TextCleaner.Clean(text));

    [GeneratedRegex("\u001b\\[[0-9;]*m")]
    private static partial Regex Sequence();
}
