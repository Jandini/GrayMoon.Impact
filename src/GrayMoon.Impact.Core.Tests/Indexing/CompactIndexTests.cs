using System.Collections;
using GrayMoon.Impact.Core.Indexing;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Indexing;

public sealed class CompactIndexTests
{
    [Fact]
    public void Adaptive_postings_round_trip_and_select_smallest_payload()
    {
        const int size = 8192;
        Check([], PostingSet.Empty, 0);
        Check(Enumerable.Range(0, size).ToArray(), PostingSet.All, 0);
        Check([2, 1024, 8191], PostingSet.Delta, 5);
        Check(Enumerable.Range(128, 5000).ToArray(), PostingSet.Runs, 4);
        Check(Enumerable.Range(0, size / 2).Select(i => i * 2).ToArray(), PostingSet.Bitmap, size / 8);

        static void Check(int[] ids, byte kind, int bytes)
        {
            var builder = new PostingBuilder(size);
            foreach (var id in ids) { builder.Add(id); builder.Add(id); }
            var set = builder.Finish();
            Assert.Equal(kind, set.Kind);
            Assert.Equal(bytes, set.Data.Length);
            var read = PostingSet.Decode(set.Kind, set.Data, size);
            Assert.Equal(ids.Length, read.Count);
            Assert.Equal(ids, read.Ids(size));
            var selected = new BitArray(size);
            read.UnionInto(selected);
            Assert.Equal(ids, Enumerable.Range(0, size).Where(i => selected[i]));
        }
    }

    [Fact]
    public void Adaptive_postings_preserve_random_sets_and_unions()
    {
        var random = new Random(17);
        foreach (var size in new[] { 1, 7, 8, 9, 127, 128, 129, 6200, 65537 })
        {
            var first = Enumerable.Range(0, size).Where(_ => random.Next(5) == 0).ToArray();
            var second = Enumerable.Range(0, size).Where(_ => random.Next(3) == 0).ToArray();
            var selected = new BitArray(size);
            foreach (var ids in new[] { first, second })
            {
                var set = PostingSet.Encode(size, ids);
                var read = PostingSet.Decode(set.Kind, set.Data, size);
                Assert.Equal(ids, read.Ids(size));
                read.UnionInto(selected);
            }
            Assert.Equal(first.Union(second).Order(), Enumerable.Range(0, size).Where(i => selected[i]));
        }
    }

    [Fact]
    public void Corrupt_postings_are_rejected()
    {
        Assert.Throws<InvalidDataException>(() => PostingSet.Decode(PostingSet.Delta, [0], 100));
        Assert.Throws<InvalidDataException>(() => PostingSet.Decode(PostingSet.Delta, [128], 100));
        Assert.Throws<InvalidDataException>(() => PostingSet.Decode(PostingSet.Runs, [1, 101], 100));
        Assert.Throws<InvalidDataException>(() => PostingSet.Decode(PostingSet.Bitmap, [0, 128], 9));
    }

    [Fact]
    public void Large_shared_index_is_small_and_round_trips_without_expanding_test_names()
    {
        using var folder = new TempFolder();
        const int size = 12_000;
        var names = Enumerable.Range(0, size).Select(i => $"Demo.LongNamespace.VisualizationTests.Method_{i:D5}").ToArray();
        var counts = Enumerable.Repeat(1, size).ToArray();
        var all = PostingSet.Every(size);
        var dependencies = new Dictionary<string, PostingSet>(RepoPath.Comparer);
        for (var i = 0; i < 400; i++) dependencies.Add($"src/shared/File{i:D4}.cs", all);
        dependencies.Add("src/activity/layout.js", PostingSet.Encode(size, [3, 73, 902]));
        dependencies.Add("src/activity", PostingSet.Encode(size, [73, 110]));
        var project = new RecordedProject("tests/T.csproj", names, counts, dependencies,
            PostingSet.Encode(size, [11]), PostingSet.Encode(size, [73]));
        var index = new DependencyIndex(IndexStore.Version, folder.Path, new string('a', 40), "Debug",
            [project.Project], [project]);
        var file = Path.Combine(folder.Path, "compact.gmi");
        CompactIndexCodec.Write(file, index);
        Assert.InRange(new FileInfo(file).Length, 1, 128 * 1024);
        var loaded = Assert.Single(CompactIndexCodec.Read(file).Recordings);
        Assert.Equal(names, loaded.Names);
        Assert.Equal(counts, loaded.Counts);
        Assert.Equal(402, loaded.DependencyCount);
        Assert.Equal(0, loaded.Dependencies["src/shared/File0000.cs"].Data.Length);
        Assert.Equal(size, loaded.Dependencies["src/shared/File0000.cs"].Count);
        Assert.Equal([3, 73, 902], loaded.Dependencies["src/activity/layout.js"].Ids(size));
        var selected = new BitArray(size);
        loaded.Uncertain.UnionInto(selected);
        foreach (var set in loaded.Lookup("src/activity/layout.js")) set.UnionInto(selected);
        Assert.Equal([3, 11, 73, 110, 902], Enumerable.Range(0, size).Where(i => selected[i]));

        using (var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = stream.Length - 1;
            var value = stream.ReadByte();
            stream.Position--;
            stream.WriteByte((byte)(value ^ 1));
        }
        Assert.Throws<InvalidDataException>(() => CompactIndexCodec.Read(file));
    }
}
