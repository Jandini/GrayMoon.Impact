using System.Xml;
using System.Xml.Linq;

namespace GrayMoon.Impact.Core.Running;

/// <summary>The result file of VSTest (TRX) for one target framework.</summary>
/// <param name="RunnerErrors">Errors that are not the result of a test, such as a test host that ended too early.</param>
internal sealed record ResultFile(IReadOnlyList<TestResult> Tests, IReadOnlyList<string> RunnerErrors, string? RunId)
{
    private static readonly XNamespace Namespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <exception cref="XmlException">The file is damaged.</exception>
    public static ResultFile Read(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != Namespace + "TestRun" || root.Element(Namespace + "ResultSummary") is not { } summary)
            throw new XmlException("The file is not a complete result file.");

        var classes = root.Descendants(Namespace + "UnitTest")
            .Where(test => test.Attribute("id") is not null)
            .GroupBy(test => test.Attribute("id")!.Value)
            .ToDictionary(group => group.Key, group => group.First().Element(Namespace + "TestMethod"));

        var tests = root.Descendants(Namespace + "UnitTestResult")
            .Select(result => new TestResult(
                result.Attribute("testName")?.Value ?? throw new XmlException("A test has no name."),
                classes.GetValueOrDefault(result.Attribute("testId")?.Value ?? "")?.Attribute("className")?.Value,
                Status(result.Attribute("outcome")?.Value),
                result.Descendants(Namespace + "Message").FirstOrDefault()?.Value)
                {
                    MethodName = classes.GetValueOrDefault(result.Attribute("testId")?.Value ?? "")?.Attribute("name")?.Value,
                    CaseId = Guid.TryParse(result.Attribute("testId")?.Value, out var id) ? id : null,
                })
            .ToList();

        var errors = summary.Descendants(Namespace + "RunInfo")
            .Where(info => info.Attribute("outcome")?.Value == "Error")
            .Select(info => info.Element(Namespace + "Text")?.Value.Trim() ?? "")
            .Where(text => !IsReportedTestFailure(text, tests))
            .ToList();

        var outcome = summary.Attribute("outcome")?.Value;
        var failed = tests.Count(test => test.Status == TestResultStatus.Failed);
        var passed = tests.Count(test => test.Status == TestResultStatus.Passed);
        if (outcome is not ("Completed" or "Passed" or "Failed") || (outcome == "Failed") != (failed > 0))
            errors.Add($"The test run did not complete consistently (outcome: {outcome ?? "missing"}).");

        var outcomes = root.Descendants(Namespace + "UnitTestResult").Select(result => result.Attribute("outcome")?.Value);
        if (outcomes.Any(value => value is not ("Passed" or "Failed" or "NotExecuted" or "Inconclusive")))
            errors.Add("The result contains an unsupported or incomplete test outcome.");

        var counters = summary.Element(Namespace + "Counters");
        bool Matches(string name, int expected) =>
            int.TryParse(counters?.Attribute(name)?.Value, out var count) && count == expected;
        if (!Matches("total", tests.Count) || !Matches("executed", passed + failed)
            || !Matches("passed", passed) || !Matches("failed", failed))
            errors.Add("The run counters are missing or disagree with the individual test results.");

        foreach (var name in new[] { "error", "timeout", "aborted", "passedButRunAborted", "notRunnable", "disconnected", "warning", "inProgress", "pending" })
        {
            if (counters?.Attribute(name) is { } counter && (!int.TryParse(counter.Value, out var count) || count != 0))
                errors.Add($"The run counter '{name}' indicates an incomplete result.");
        }

        return new ResultFile(tests, errors, root.Attribute("id")?.Value);
    }

    // A framework prefix alone is not evidence that an error belongs to an individual test.
    private static bool IsReportedTestFailure(string text, IReadOnlyList<TestResult> tests)
    {
        if (!text.StartsWith("[xUnit.net ", StringComparison.Ordinal))
            return false;
        var end = text.IndexOf(']');
        if (end < 0)
            return false;
        var message = text[(end + 1)..].Trim();
        return tests.Any(test => test.Status == TestResultStatus.Failed
            && message == test.Name + " [FAIL]");
    }

    /// <summary>A result that is not known counts as failed, so that it cannot look like success.</summary>
    private static TestResultStatus Status(string? outcome) => outcome switch
    {
        "Passed" => TestResultStatus.Passed,
        "NotExecuted" or "Inconclusive" => TestResultStatus.Skipped,
        _ => TestResultStatus.Failed,
    };
}
