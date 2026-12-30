using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Projects;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class RecordingBatchesTests
{
    [Fact]
    public void Shared_dependencies_can_share_a_batch_after_serial_preparation()
    {
        static Project Create(string path) => new(path, new HashSet<string>(), [], true, false);
        var a = Create("A.csproj");
        var b = Create("B.csproj");
        var c = Create("C.csproj");
        var common = Create("Common.csproj");
        (Project Project, int Number, IReadOnlyList<Project> Closure)[] input =
            [(a, 1, [a, common]), (b, 2, [b, common]), (c, 3, [c])];
        var batches = RecordingBatches.Create(input, 2).ToArray();
        Assert.Equal(2, batches.Length);
        Assert.Equal(new[] { a, b }, batches[0].Select(item => item.Project));
        Assert.Equal(c, Assert.Single(batches[1]).Project);
        Assert.Equal(3, RecordingBatches.Create(input, 1).Count());
    }
}
