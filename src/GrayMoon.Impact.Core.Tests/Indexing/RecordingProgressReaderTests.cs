using GrayMoon.Impact.Core.Indexing;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class RecordingProgressReaderTests
{
    [Theory]
    [InlineData("3\t2", 3, 2)]
    [InlineData("0\t0", 0, 0)]
    public void Reads_complete_snapshots(string text, int started, int completed)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text);
            Assert.Equal((started, completed, (string?)null), RecordingProgressReader.Read(path)!.Value);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Reads_current_test_identity()
    {
        var path = Path.GetTempFileName();
        try
        {
            var name = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Demo.Tests.Slow"));
            File.WriteAllText(path, "3\t2\t" + name);
            Assert.Equal((3, 2, "Demo.Tests.Slow"), RecordingProgressReader.Read(path)!.Value);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("1\t2")]
    [InlineData("-1\t0")]
    [InlineData("3\t")]
    [InlineData("3\t2\t1")]
    [InlineData("3\t2\tinvalid-base64")]
    public void Ignores_unusable_snapshots(string text)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text);
            Assert.Null(RecordingProgressReader.Read(path));
        }
        finally { File.Delete(path); }
        Assert.Null(RecordingProgressReader.Read(path));
    }
}
