using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class RecordingDurationTests
{
    [Theory]
    [InlineData(0L, "0.0s")]
    [InlineData(183L, "0.2s")]
    [InlineData(35031L, "35.0s")]
    [InlineData(59950L, "1m 0.0s")]
    [InlineData(70673L, "1m 10.7s")]
    [InlineData(2565788L, "42m 45.8s")]
    [InlineData(2665535L, "44m 25.5s")]
    [InlineData(76014L, "1m 16.0s")]
    [InlineData(3599950L, "1h 0m 0.0s")]
    [InlineData(7320123L, "2h 2m 0.1s")]
    public void Formats_elapsed_time(long milliseconds, string expected) =>
        Assert.Equal(expected, RecordingDuration.Format(milliseconds));
}
