using System.Text.Json;
using GrayMoon.Impact.Core.Selection.FineGrained;
using GrayMoon.Impact.Core.Tests.Support;

namespace GrayMoon.Impact.Core.Tests.Selection.FineGrained;

public sealed class OutputContentTests
{
    [Fact]
    public void Web_asset_manifest_normalizes_checkout_paths_but_not_asset_tree()
    {
        using var before = new TempFolder();
        using var after = new TempFolder();
        const string name = "App.staticwebassets.runtime.json";
        var names = new HashSet<string> { "App.dll" };
        string Write(TempFolder folder, string asset) => folder.Write(name,
            JsonSerializer.Serialize(new
            {
                ContentRoots = new[] { Path.Combine(folder.Path, "wwwroot") + Path.DirectorySeparatorChar },
                Root = new { Children = new Dictionary<string, string> { [asset] = "asset" } },
            }));
        string Hash(TempFolder folder, string asset) =>
            OutputContent.Hash(Write(folder, asset), name, folder.Path, names);
        Assert.Equal(Hash(before, "main.js"), Hash(after, "main.js"));
        Assert.NotEqual(Hash(before, "main.js"), Hash(after, "other.js"));
    }

    [Fact]
    public void Coverage_map_exclusion_is_exact()
    {
        Assert.True(OutputContent.IsCoverageMap(".msCoverageSourceRootsMapping_Tests", "Tests"));
        Assert.True(OutputContent.IsCoverageMap("CoverletSourceRootsMapping_Tests", "Tests"));
        Assert.False(OutputContent.IsCoverageMap("data/.msCoverageSourceRootsMapping_Tests", "Tests"));
        Assert.False(OutputContent.IsCoverageMap("CoverletSourceRootsMapping_Other", "Tests"));
    }
}
