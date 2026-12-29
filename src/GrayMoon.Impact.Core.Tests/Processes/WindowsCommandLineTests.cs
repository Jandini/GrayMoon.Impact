using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using GrayMoon.Impact.Core.Processes;

namespace GrayMoon.Impact.Core.Tests.Processes;

public sealed class WindowsCommandLineTests
{
    private static readonly string[] Arguments =
    [
        "", "plain", "two words", "tab\there", @"C:\folder\", @"C:\my folder\", "say \"hi\"", @"back\""quote", @"a\\b c\\",
        "\"", "'single'", "%PATH%", "a&b|c>d", "ż", "line\nbreak",
    ];

    [Fact]
    public void Quotes_only_when_necessary() =>
        Assert.Equal(@"""C:\a b\x.exe"" plain """" ""a b\\"" ""\""""", WindowsCommandLine.Create(@"C:\a b\x.exe", ["plain", "", @"a b\", "\""]));

    [Fact]
    public void Rejects_a_null_character() =>
        Assert.Throws<ArgumentException>(() => WindowsCommandLine.Create("x.exe", ["a\0b"]));

    [Fact]
    public void Windows_reads_the_same_arguments_again()
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal(["x.exe", .. Arguments], Split(WindowsCommandLine.Create("x.exe", Arguments)));
    }

    [SupportedOSPlatform("windows")]
    private static string[] Split(string line)
    {
        var list = CommandLineToArgv(line, out var count);
        try
        {
            return [.. Enumerable.Range(0, count).Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, index * nint.Size))!)];
        }
        finally
        {
            Marshal.FreeHGlobal(list);
        }
    }

    [DllImport("shell32.dll", EntryPoint = "CommandLineToArgvW", CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgv(string line, out int count);
}
