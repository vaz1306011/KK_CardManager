using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>左側篩選樹的節點。</summary>
public sealed class FilterNodeTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private static FilterNode Node(Library lib, string key) =>
        FilterNode.Build(lib).SelectMany(r => r.SelfAndDescendants()).First(n => n.Key == key);

    [Fact]
    public void 選到項目或未設定時藏起那個類別的欄位()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), @"甲\合集");

        Assert.Equal("cat:作者", Node(lib, "item:作者:甲").RedundantColumn);
        Assert.Equal("cat:作者", Node(lib, @"item:作者:甲\合集").RedundantColumn);
        Assert.Equal("cat:作品", Node(lib, "none:作品").RedundantColumn);
        Assert.Null(Node(lib, "cat:作者").RedundantColumn);
        Assert.Null(Node(lib, "all").RedundantColumn);
    }

    [Fact]
    public void 選到有子項目的項目時只包含直接放在那裡的卡片()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), @"甲\合集");
        var roots = FilterNode.Build(lib);
        FilterNode.UpdateCounts(roots, lib, [card]);
        FilterNode Find(string key) => roots.SelectMany(r => r.SelfAndDescendants()).First(n => n.Key == key);

        Assert.False(Find("item:作者:甲").Match(card));
        Assert.Equal(0, Find("item:作者:甲").Count);
        Assert.True(Find(@"item:作者:甲\合集").Match(card));
        Assert.Equal(1, Find(@"item:作者:甲\合集").Count);
        Assert.True(Find("cat:作者").Match(card));
        Assert.Equal(1, Find("cat:作者").Count);
    }
}
