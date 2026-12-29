namespace GrayMoon.Impact.Core;

/// <param name="Code">One of <see cref="WarningCodes"/>. It is stable, the message is not.</param>
/// <param name="Path">The project of the warning.</param>
public sealed record ImpactWarning(string Code, string Path, string Message);

public static class WarningCodes
{
    public const string TestPackagesIndirect = "test-packages-indirect";
    public const string ProjectNotRestored = "project-not-restored";
    public const string ReferenceOutsideRepository = "reference-outside-repository";
    public const string ReferenceNotFound = "reference-not-found";
    public const string MtpWithoutTests = "mtp-without-tests";
    public const string MtpNotSupported = "mtp-not-supported";
}
