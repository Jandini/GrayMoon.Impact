using System.Xml;
using System.Xml.Linq;

namespace GrayMoon.Impact.Core.Running;

/// <summary>The result file of VSTest (TRX) for one target framework.</summary>
/// <param name="RunnerErrors">Errors that are not the result of a test, such as a test host that ended too early.</param>
internal sealed record ResultFile(IReadOnlyList<TestResult> Tests, IReadOnlyList<string> RunnerErrors)
{
    /// <summary>xUnit also writes a line for each failed test as an error of the run.</summary>
    private const string TestFrameworkLine = "[xUnit.net";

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
            .ToDictionary(group => group.Key, group => group.First().Element(Namespace + "TestMethod")?.Attribute("className")?.Value);

        var tests = root.Descendants(Namespace + "UnitTestResult")
            .Select(result => new TestResult(
                result.Attribute("testName")?.Value ?? throw new XmlException("A test has no name."),
                classes.GetValueOrDefault(result.Attribute("testId")?.Value ?? ""),
                Status(result.Attribute("outcome")?.Value),
                result.Descendants(Namespace + "Message").FirstOrDefault()?.Value))
            .ToList();

        var errors = summary.Descendants(Namespace + "RunInfo")
            .Where(info => info.Attribute("outcome")?.Value == "Error")
            .Select(info => info.Element(Namespace + "Text")?.Value.Trim() ?? "")
            .Where(text => !text.StartsWith(TestFrameworkLine, StringComparison.Ordinal))
            .ToList();
        return new ResultFile(tests, errors);
    }

    /// <summary>A result that is not known counts as failed, so that it cannot look like success.</summary>
    private static TestResultStatus Status(string? outcome) => outcome switch
    {
        "Passed" or "PassedButRunAborted" or "Warning" => TestResultStatus.Passed,
        "NotExecuted" or "Inconclusive" or "NotRunnable" => TestResultStatus.Skipped,
        _ => TestResultStatus.Failed,
    };
}
