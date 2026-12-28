using GrayMoon.Impact.Core.Selection;

namespace GrayMoon.Impact.Core.Running;

public enum ShadowVerdict
{
    /// <summary>The plan contains the failed test.</summary>
    Included,

    /// <summary>The plan does not contain the failed test.</summary>
    Missed,

    /// <summary>The result file does not give the class, so the comparison has no safe answer.</summary>
    Unknown,
}

/// <summary>Compares the failed tests of the full suite with the plan. It cannot prove that a plan is complete.</summary>
public static class ShadowComparison
{
    public static bool Contains(TestPlan plan, ProjectRun run) => plan.Projects.Any(project => project.Path == run.Path);

    public static ShadowVerdict Compare(TestPlan plan, ProjectRun run, TestResult failedTest) =>
        failedTest.ClassName is null ? ShadowVerdict.Unknown
        : Contains(plan, run) && (plan.ClassesOf(run.Path) is not { } classes || classes.Contains(failedTest.ClassName)) ? ShadowVerdict.Included
        : ShadowVerdict.Missed;
}
