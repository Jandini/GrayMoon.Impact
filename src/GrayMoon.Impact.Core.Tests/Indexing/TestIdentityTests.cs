using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Running;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class TestIdentityTests
{
    private const string Method = "Demo.Tests.Reader";
    private static readonly Guid Case = Guid.Parse("b52ba89b-c827-49fa-b871-7b58e398fa12");
    private static readonly Guid Other = Guid.Parse("88fa3b16-2e51-43ec-b25d-d38f50c3048d");
    private static readonly string Key = Case.ToString("D");

    private static TestResult Row(Guid id, string argument = "a.b", TestResultStatus status = TestResultStatus.Passed) =>
        new("display", "Demo.Tests", status, null)
        { MethodName = "Reader(\"" + argument + "\")", CaseId = id };

    private static RecordingWeaver.Site[] Sites =>
        [new(["tests/Tests.cs"], Method, true), new(["tests/Other.cs"], "Demo.Tests.Other")];

    [Fact]
    public void Deferred_theory_has_one_lifecycle_case_and_multiple_result_rows()
    {
        var result = TestIdentityReconciler.Reconcile(
            new Dictionary<string, RecordedCase> { [Key] = new(Method, 1) },
            new Dictionary<string, Dictionary<int, int>> { [Key] = new() { [0] = 2 } },
            [Row(Case), Row(Case, "c.d")], Sites);
        Assert.Equal(2, result.Methods[Method]);
        Assert.Equal(Method, result.ScopeMethods[Key]);
        Assert.Contains(Method, result.Theories);
        Assert.Empty(result.Uncertain);
    }

    [Fact]
    public void Separate_theory_case_guids_union_under_one_method()
    {
        var other = Other.ToString("D");
        var result = TestIdentityReconciler.Reconcile(
            new Dictionary<string, RecordedCase> { [Key] = new(Method + "(a.b)", 1), [other] = new(Method + "(c.d)", 1) },
            new Dictionary<string, Dictionary<int, int>> { [Key] = new() { [0] = 1 }, [other] = new() { [0] = 1 } },
            [Row(Case), Row(Other, "c.d")], Sites);
        Assert.Equal(2, result.Methods[Method]);
        Assert.Equal(Method, result.ScopeMethods[other]);
    }

    [Fact]
    public void Rejects_missing_or_wrong_method_evidence()
    {
        var cases = new Dictionary<string, RecordedCase> { [Key] = new(Method, 1) };
        Assert.Throws<InvalidDataException>(() => TestIdentityReconciler.Reconcile(cases,
            new Dictionary<string, Dictionary<int, int>> { [Key] = new() { [0] = 1 } },
            [Row(Case), Row(Case, "second")], Sites));
        Assert.Throws<InvalidDataException>(() => TestIdentityReconciler.Reconcile(cases,
            new Dictionary<string, Dictionary<int, int>> { [Key] = new() { [1] = 1 } },
            [Row(Case)], Sites));
    }

    [Fact]
    public void Skipped_row_without_callbacks_remains_uncertain()
    {
        var result = TestIdentityReconciler.Reconcile(
            new Dictionary<string, RecordedCase>(), new Dictionary<string, Dictionary<int, int>>(),
            [Row(Case, status: TestResultStatus.Skipped)], Sites);
        Assert.Contains(Method, result.Uncertain);
        Assert.Equal(1, result.Methods[Method]);
    }

    [Fact]
    public void Normalizes_parameterized_trx_class_split()
    {
        var row = new TestResult("display", "Demo.Tests.Reader(\"a", TestResultStatus.Passed, null)
        { MethodName = "b\")", CaseId = Case };
        Assert.Equal(Method, TestIdentity.Method(row));
    }
}
