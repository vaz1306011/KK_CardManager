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
    public void 選到項目時那個類別的欄位全部一樣才藏起來()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");

        Assert.Equal("cat:作者", Node(lib, "item:作者:甲").RedundantColumn(lib.Cards));
        Assert.Equal("cat:作品", Node(lib, "none:作品").RedundantColumn(lib.Cards));
        Assert.Null(Node(lib, "cat:作者").RedundantColumn(lib.Cards));
        Assert.Null(Node(lib, "all").RedundantColumn(lib.Cards));

        // 同時掛了別的作者，欄位內容不只是選到的那個
        lib.AddTag(card, author, "乙");
        Assert.Null(Node(lib, "item:作者:甲").RedundantColumn(lib.Cards));
    }

    [Fact]
    public void 有卡片在子項目時上層項目照常顯示欄位()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作品"), @"系列\第一部");

        Assert.Null(Node(lib, "item:作品:系列").RedundantColumn(lib.Cards));
        Assert.Equal("cat:作品", Node(lib, @"item:作品:系列\第一部").RedundantColumn(lib.Cards));
    }
}
