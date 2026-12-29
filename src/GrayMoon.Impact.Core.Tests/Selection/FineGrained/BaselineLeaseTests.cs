using GrayMoon.Impact.Core.Selection.FineGrained;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Selection.FineGrained;

public sealed class BaselineLeaseTests
{
    [Fact]
    public void Stable_location_is_reused_but_not_shared_concurrently()
    {
        using var folder = new TempFolder();
        string path;
        using (var first = BaselineLease.Acquire(folder.Path, folder.Path))
        {
            path = first.Path;
            using var concurrent = BaselineLease.Acquire(folder.Path, folder.Path);
            Assert.NotEqual(path, concurrent.Path);
        }
        using var next = BaselineLease.Acquire(folder.Path, folder.Path);
        Assert.Equal(path, next.Path);
    }

    [Fact]
    public void Leftover_checkout_is_not_taken_or_deleted()
    {
        using var folder = new TempFolder();
        string path;
        using (var first = BaselineLease.Acquire(folder.Path, folder.Path))
        {
            path = first.Path;
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");
        }
        using var next = BaselineLease.Acquire(folder.Path, folder.Path);
        Assert.NotEqual(path, next.Path);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
    }
}
