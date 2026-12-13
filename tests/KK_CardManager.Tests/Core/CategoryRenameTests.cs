using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>類別（大分類）改名：資料夾跟著名稱時一起改名，裡面的最愛、tag 重新讀取後都還在。</summary>
public sealed class CategoryRenameTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void 資料夾跟著名稱時一起改名_最愛和tag都保留()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        var work = lib.Cat("作品");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, work, "乙");
        lib.SetCardFavorite(card, true);
        lib.SetItemFavorite(author, "甲", true);
        lib.SetItemFavorite(work, "乙", true);
        var section = lib.Section;
        section.ColumnWidths["cat:作者"] = 123;
        section.HiddenColumns = ["cat:作者"];
        section.LastFilter = "item:作者:甲";

        var failed = CategoryRename.Rename(section, lib.Root, author, "畫師");

        Assert.Empty(failed);
        Assert.Equal("畫師", author.Name);
        Assert.Equal("畫師", author.Folder);
        Assert.False(Directory.Exists(Path.Combine(lib.Root, "作者")));
        Assert.Equal(@"畫師\#Fevorite", section.EffectiveFavoriteFolder);
        Assert.Equal(123, section.ColumnWidths["cat:畫師"]);
        Assert.Equal(["cat:畫師"], section.HiddenColumns);
        Assert.Equal("item:畫師:甲", section.LastFilter);

        var re = TestLibrary.Load(_tmp, section);
        var c = Assert.Single(re.Cards);
        Assert.Equal(["甲"], c.TagsOf("畫師"));
        Assert.Equal(["乙"], c.TagsOf("作品"));
        Assert.True(c.IsFavorite);
        Assert.True(re.IsFavoriteItem("畫師", "甲"));
        Assert.True(re.IsFavoriteItem("作品", "乙"));
        Assert.Empty(re.Errors);
    }

    [Fact]
    public void 只改大小寫也能改名()
    {
        var section = TestLibrary.FemaleSection();
        section.Categories.Add(new CategoryConfig { Name = "tag", Folder = "tag" });
        var lib = TestLibrary.Load(_tmp, section);
        var tag = lib.Cat("tag");
        Directory.CreateDirectory(Path.Combine(lib.Root, "tag", "x"));

        CategoryRename.Rename(section, lib.Root, tag, "Tag");

        Assert.Equal("Tag", tag.Folder);
        Assert.Contains("Tag", Directory.GetDirectories(lib.Root).Select(Path.GetFileName));
        Assert.True(Directory.Exists(Path.Combine(lib.Root, "Tag", "x")));
    }

    [Fact]
    public void 資料夾和名稱不同時只改名稱()
    {
        var section = TestLibrary.FemaleSection();
        var lib = TestLibrary.Load(_tmp, section);
        var root = section.Categories.First();
        root.Folder = "自訂";
        Directory.CreateDirectory(Path.Combine(lib.Root, "自訂"));

        CategoryRename.Rename(section, lib.Root, root, "新名");

        Assert.Equal("新名", root.Name);
        Assert.Equal("自訂", root.Folder);
        Assert.True(Directory.Exists(Path.Combine(lib.Root, "自訂")));
    }

    [Theory]
    [InlineData("作品")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("new")]
    public void 名稱重複或不合法時不改(string name)
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        Assert.Throws<InvalidOperationException>(() => CategoryRename.Rename(lib.Section, lib.Root, author, name));
        Assert.Equal("作者", author.Name);
        Assert.True(Directory.Exists(Path.Combine(lib.Root, "作者")));
    }

    [Fact]
    public void 新資料夾已經存在時不改()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        Directory.CreateDirectory(Path.Combine(lib.Root, "畫師"));
        Assert.Throws<InvalidOperationException>(() => CategoryRename.Rename(lib.Section, lib.Root, author, "畫師"));
        Assert.Equal("作者", author.Name);
    }
}
