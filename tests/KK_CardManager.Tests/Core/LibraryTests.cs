using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 區塊的資料就是資料夾結構：類別\項目\卡片.png 是 tag，同一張卡的各位置是硬連結。
/// 每個動作之後重新讀一次資料夾，確認存下來的結果和記憶體裡的一樣。
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private Library Reload() => TestLibrary.Load(_tmp);

    private static Card Only(Library lib) => Assert.Single(lib.Cards);

    [Fact]
    public void 新建資料夾時由上往下通知每一層_已經有的不通知()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var created = new List<string>();
        lib.DirCreated += created.Add;
        var author = lib.Cat("作者");
        lib.AddTag(card, author, @"甲\乙");
        var cat = lib.CategoryDir(author)!;
        Assert.Equal([Path.Combine(cat, "甲"), Path.Combine(cat, @"甲\乙")], created.Skip(created.Count - 2));
        Assert.True(created.Take(created.Count - 2).All(d => cat.StartsWith(d, StringComparison.OrdinalIgnoreCase)));

        created.Clear();
        lib.AddTag(card, author, "甲");
        Assert.Empty(created);
    }

    [Fact]
    public void 匯入放到new資料夾並讀出角色名()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        Assert.Equal(Path.Combine(lib.InboxDir, "KK_014000.png"), Assert.Single(card.Paths));
        Assert.Equal("春野 櫻", card.GameName);
        Assert.True(card.InTest);
        Assert.Equal("https://db.bepis.moe/koikatsu/view/014000", card.Url);
        Assert.Equal("春野 櫻", Only(Reload()).GameName);
    }

    [Fact]
    public void 匯入內容相同的卡沿用既有的卡()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var copy = _tmp.Write(@"download\另一個檔名.png", FakeCard.Chara("春野", "櫻"));
        var (again, isNew) = lib.Import(copy);
        Assert.False(isNew);
        Assert.Same(card, again);

        var other = _tmp.Write(@"download\KK_014000 (別人).png", FakeCard.Chara("佐藤", "花子"));
        Assert.True(lib.Import(other).IsNew);
        Assert.Equal(2, Reload().Cards.Count);
    }

    [Fact]
    public void 加tag用硬連結且重新讀取後還在()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");
        lib.AddTag(card, lib.Cat("作品"), "#遊戲/某作品");

        Assert.Equal(["某作者"], card.TagsOf("作者"));
        Assert.Equal([@"#遊戲\某作品"], card.TagsOf("作品"));
        Assert.Equal(3, card.Paths.Count);
        Assert.All(card.Paths, p => Assert.Equal(card.Key, HardLink.GetKey(p)));
        Assert.Equal([@"#遊戲", @"#遊戲\某作品"], lib.Items["作品"]);

        var re = Only(Reload());
        Assert.Equal(["某作者"], re.TagsOf("作者"));
        Assert.Equal([@"#遊戲\某作品"], re.TagsOf("作品"));
    }

    [Fact]
    public void 拿掉最後一個tag時放回new_之後加tag再自動拿掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "舊作者");
        lib.SetInTest(card, false);
        Assert.False(card.InTest);

        lib.RemoveTag(card, author, "舊作者");
        Assert.Empty(card.TagsOf("作者"));
        Assert.True(card.InTest);
        Assert.True(File.Exists(Assert.Single(card.Paths)));

        // 例如在 tag 選單先取消舊作者、再勾新作者：自動放回 new 的那份要拿掉
        lib.AddTag(card, author, "新作者");
        Assert.False(card.InTest);
        Assert.Single(card.Paths);
    }

    [Fact]
    public void 換tag只拿掉來源項目本身_底下子資料夾和其他項目保留()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, author, @"甲\子");
        lib.AddTag(card, author, "乙");
        lib.SetInTest(card, false);

        lib.MoveTag(card, author, ["甲"], "丙");
        string[] expected = ["丙", @"甲\子", "乙"];
        Assert.Equal(expected.Order(), card.TagsOf("作者").Order());
        Assert.False(card.InTest);
        Assert.Equal(expected.Order(), Only(Reload()).TagsOf("作者").Order());
    }

    [Fact]
    public void 換tag換到原本的項目時不拿掉子資料夾()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, author, @"甲\子");

        lib.MoveTag(card, author, ["甲"], "甲");
        Assert.Equal(new[] { "甲", @"甲\子" }.Order(), card.TagsOf("作者").Order());
    }

    [Fact]
    public void 換tag可以一次拿掉多個來源項目()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, author, "乙");
        lib.AddTag(card, author, "丁");

        lib.MoveTag(card, author, ["甲", "乙"], "丙");
        Assert.Equal(new[] { "丙", "丁" }.Order(), card.TagsOf("作者").Order());
    }

    [Fact]
    public void 換tag來源是整個類別時拿掉其他所有項目_換到原本就有的項目不會被拿掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, author, "乙");

        lib.MoveTag(card, author, null, "乙");
        Assert.Equal(["乙"], card.TagsOf("作者"));

        lib.MoveTag(card, author, ["乙"], "乙");
        Assert.Equal(["乙"], card.TagsOf("作者"));
    }

    [Fact]
    public void 手動放進new的不會因為加tag被拿掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");
        Assert.True(card.InTest);
        Assert.Equal(2, card.Paths.Count);
    }

    [Fact]
    public void 唯一的位置不能移出new()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        Assert.Throws<InvalidOperationException>(() => lib.SetInTest(card, false));
        Assert.True(File.Exists(Assert.Single(card.Paths)));
    }

    [Fact]
    public void 最愛卡片()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.SetCardFavorite(card, true);
        Assert.True(card.IsFavorite);
        Assert.Contains(card.Paths, p => Path.GetDirectoryName(p) == lib.FavoriteDir);

        var reLib = Reload();
        var re = Only(reLib);
        Assert.True(re.IsFavorite);
        // 最愛資料夾在作者底下，但不算作者這個類別的項目
        Assert.Empty(re.TagsOf("作者"));
        Assert.Empty(reLib.Items["作者"]);

        reLib.SetCardFavorite(re, false);
        Assert.False(Only(Reload()).IsFavorite);
    }

    [Fact]
    public void 最愛項目用junction且重新讀取後還在()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        lib.AddTag(card, work, "某作品");
        lib.SetItemFavorite(work, "某作品", true);
        Assert.True(lib.IsFavoriteItem("作品", "某作品"));

        var reLib = Reload();
        Assert.True(reLib.IsFavoriteItem("作品", "某作品"));
        // junction 不能讓卡片被算兩次
        Assert.Equal(["某作品"], Only(reLib).TagsOf("作品"));

        reLib.SetItemFavorite(reLib.Cat("作品"), "某作品", false);
        Assert.False(Reload().IsFavoriteItem("作品", "某作品"));
        Assert.True(Directory.Exists(Path.Combine(lib.CategoryDir(work), "某作品")));
    }

    [Fact]
    public void 改檔名時所有位置一起改且保留依檔名比對的網址()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");
        lib.RenameFile(card, "新名字.png");

        Assert.Equal("新名字.png", card.FileName);
        Assert.All(card.Paths, p => Assert.Equal("新名字.png", Path.GetFileName(p)));
        Assert.All(card.Paths, p => Assert.True(File.Exists(p)));
        var re = Only(Reload());
        Assert.Equal("新名字.png", re.FileName);
        Assert.Equal("https://db.bepis.moe/koikatsu/view/014000", re.Url);
    }

    [Fact]
    public void 改檔名遇到同名檔案時整個取消()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");
        _tmp.Write(Path.Combine(lib.CategoryDir(lib.Cat("作者")), "某作者", "撞名.png"), [1]);

        Assert.Throws<InvalidOperationException>(() => lib.RenameFile(card, "撞名"));
        Assert.All(card.Paths, p => Assert.Equal("KK_014000.png", Path.GetFileName(p)));
        Assert.All(card.Paths, p => Assert.True(File.Exists(p)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("結尾是點.")]
    public void 不能用的檔名(string name)
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        Assert.Throws<InvalidOperationException>(() => lib.RenameFile(card, name));
    }

    [Fact]
    public void 項目改名時卡片和最愛項目跟著改()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        lib.AddTag(card, work, "#遊戲/舊名");
        lib.SetItemFavorite(work, @"#遊戲\舊名", true);

        var (newItem, favErrors) = lib.RenameItem(work, @"#遊戲\舊名", "新名");
        Assert.Equal(@"#遊戲\新名", newItem);
        Assert.Empty(favErrors);
        Assert.Equal([@"#遊戲\新名"], card.TagsOf("作品"));
        Assert.All(card.Paths, p => Assert.True(File.Exists(p)));

        var reLib = Reload();
        Assert.Equal([@"#遊戲\新名"], Only(reLib).TagsOf("作品"));
        Assert.True(reLib.IsFavoriteItem("作品", @"#遊戲\新名"));
        Assert.False(reLib.IsFavoriteItem("作品", @"#遊戲\舊名"));
    }

    [Fact]
    public void 項目改成已經存在的名稱時取消()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.AddTag(card, author, "乙");
        Assert.Throws<InvalidOperationException>(() => lib.RenameItem(author, "甲", "乙"));
        Assert.Equal(["乙", "甲"], card.TagsOf("作者").Order().ToArray());
    }

    [Fact]
    public void 刪除項目時只在那裡的卡放回new()
    {
        var lib = TestLibrary.Load(_tmp);
        var author = lib.Cat("作者");
        var a = lib.Import(_tmp.Write(@"download\a.png", FakeCard.Chara("a", "a"))).Card;
        var b = lib.Import(_tmp.Write(@"download\b.png", FakeCard.Chara("b", "b"))).Card;
        lib.AddTag(a, author, "要刪的");
        lib.AddTag(b, author, "要刪的");
        lib.AddTag(b, author, "其他");
        lib.SetInTest(a, false);
        lib.SetInTest(b, false);

        Assert.Equal([a], lib.CardsOnlyInItem(author, "要刪的"));
        var leftover = lib.DeleteItem(author, "要刪的");

        Assert.Empty(leftover);
        Assert.False(Directory.Exists(Path.Combine(lib.CategoryDir(author), "要刪的")));
        Assert.DoesNotContain("要刪的", lib.Items["作者"]);
        Assert.True(a.InTest);
        Assert.Empty(a.TagsOf("作者"));
        Assert.False(b.InTest);
        Assert.Equal(["其他"], b.TagsOf("作者"));
        Assert.Equal(2, Reload().Cards.Count);
    }

    [Fact]
    public void 新增子分類會建立空資料夾()
    {
        var lib = TestLibrary.Load(_tmp);
        var work = lib.Cat("作品");

        Assert.Equal("#遊戲", lib.CreateItem(work, null, " #遊戲 "));
        Assert.Equal(@"#遊戲\某作品", lib.CreateItem(work, "#遊戲", "某作品"));
        Assert.True(Directory.Exists(Path.Combine(lib.CategoryDir(work), "#遊戲", "某作品")));
        Assert.Equal(["#遊戲", @"#遊戲\某作品"], lib.Items["作品"]);
        Assert.Equal(["#遊戲", @"#遊戲\某作品"], Reload().Items["作品"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("甲")]
    [InlineData("#Fevorite")]
    public void 不能新增的子分類名稱(string name)
    {
        var lib = TestLibrary.Load(_tmp);
        var author = lib.Cat("作者");
        lib.CreateItem(author, null, "甲");

        Assert.Throws<InvalidOperationException>(() => lib.CreateItem(author, null, name));
        Assert.Equal(["甲"], lib.Items["作者"]);
    }

    [Fact]
    public void 新增分類會建立資料夾_沿用裡面已有的項目()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        _tmp.Write(Path.Combine(lib.Root, "系列", "甲", "a.png"), File.ReadAllBytes(card.Paths[0]));
        lib = Reload();

        var cat = lib.AddCategory(" 系列 ");

        Assert.Equal(["作者", "作品", "系列"], lib.Categories.Select(c => c.Name));
        Assert.Equal(["甲"], lib.Items["系列"]);
        Assert.Contains(lib.Cards, c => c.TagsOf("系列").Count > 0);
        Assert.True(Directory.Exists(lib.CategoryDir(cat)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a,b")]
    [InlineData("作者")]
    [InlineData("new")]
    public void 不能新增的分類名稱(string name)
    {
        var lib = TestLibrary.Load(_tmp);
        Assert.Throws<InvalidOperationException>(() => lib.AddCategory(name));
        Assert.Equal(["作者", "作品"], lib.Categories.Select(c => c.Name));
    }

    [Fact]
    public void 刪除分類只從清單拿掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");

        lib.RemoveCategory(author);

        Assert.Equal(["作品"], lib.Categories.Select(c => c.Name));
        Assert.Empty(card.TagsOf("作者"));
        Assert.True(Directory.Exists(Path.Combine(lib.Root, "作者", "甲")));
        lib.AddCategory("作者");
        Assert.Equal(["甲"], card.TagsOf("作者"));
    }

    [Fact]
    public void 拖移分類插到間隔裡()
    {
        var lib = TestLibrary.Load(_tmp);
        lib.AddCategory("系列");
        string[] Names() => lib.Categories.Select(c => c.Name).ToArray();

        lib.MoveCategory(lib.Cat("作者"), 3);
        Assert.Equal(["作品", "系列", "作者"], Names());
        lib.MoveCategory(lib.Cat("作者"), 0);
        Assert.Equal(["作者", "作品", "系列"], Names());
        lib.MoveCategory(lib.Cat("系列"), 1);
        Assert.Equal(["作者", "系列", "作品"], Names());
        // 放回原本的位置（自己上方或下方的間隔）不變
        lib.MoveCategory(lib.Cat("系列"), 1);
        lib.MoveCategory(lib.Cat("系列"), 2);
        Assert.Equal(["作者", "系列", "作品"], Names());
    }

    [Fact]
    public void 刪除項目時資料夾裡有其他檔案就保留資料夾()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "某作者");
        var other = _tmp.Write(Path.Combine(lib.CategoryDir(author), "某作者", "筆記.txt"), [1]);

        Assert.Equal([other], lib.DeleteItem(author, "某作者"));
        Assert.True(File.Exists(other));
        Assert.Empty(card.TagsOf("作者"));
    }

    [Fact]
    public void 改角色名和轉換遊戲會更新所有位置()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");

        lib.RenameChara(card, " 佐藤 ", "花子");
        Assert.Equal("佐藤 花子", card.GameName);
        lib.ConvertGame(card, toSunshine: true);
        Assert.True(card.IsSunshine);

        Assert.All(card.Paths, p => Assert.Equal(new CardInfo(CardType.Chara, "佐藤 花子", true), CardReader.Read(p)));
        Assert.True(Only(Reload()).IsSunshine);
    }

    [Fact]
    public void 卡片網站存在檔案上()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp, "角色.png");
        Assert.Null(card.Url);
        lib.SetCardUrl(card, "example.com/chara");
        Assert.Equal("https://example.com/chara", Only(Reload()).Url);

        // 清除後不再依檔名自動比對
        var lib2 = Reload();
        var card2 = Only(lib2);
        lib2.RenameFile(card2, "KK_1.png");
        lib2.SetCardUrl(card2, "");
        Assert.Null(Only(Reload()).Url);
    }

    [Fact]
    public void 視窗標題顯示角色名和檔名()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var other = lib.Import(_tmp.Write(@"download\b.png", FakeCard.Chara("佐藤", "花子"))).Card;
        // 和清單的名稱顯示方式無關
        var mode = Card.NameMode;
        Card.NameMode = NameMode.FileName;
        try
        {
            Assert.Equal("春野 櫻(KK_014000.png)", card.TitleName);
            Assert.Equal("改名 - 春野 櫻(KK_014000.png)", Card.WindowTitle("改名", [card]));
            Assert.Equal("刪除 - 春野 櫻(KK_014000.png) 等 2 張", Card.WindowTitle("刪除", [card, other]));
            Assert.Equal("刪除", Card.WindowTitle("刪除", []));
        }
        finally
        {
            Card.NameMode = mode;
        }
    }

    [Fact]
    public void 沒有角色名的卡標題只顯示檔名()
    {
        var section = new Settings().Section("scene");
        _tmp.Write(Path.Combine(TestLibrary.UserData(_tmp), section.Path, "場景.png"), FakeCard.Scene());
        var card = Assert.Single(TestLibrary.Load(_tmp, section).Cards);
        Assert.Equal("模組檢查 - 場景.png", Card.WindowTitle("模組檢查", [card]));
    }

    [Fact]
    public void 場景區塊類別在根目錄時其他資料夾不算項目()
    {
        var section = new Settings().Section("scene");
        var root = Path.Combine(TestLibrary.UserData(_tmp), section.Path);
        _tmp.Write(Path.Combine(root, "某作者", "a.png"), FakeCard.Scene());
        _tmp.Write(Path.Combine(root, "new", "b.png"), FakeCard.Scene());

        var lib = TestLibrary.Load(_tmp, section);
        Assert.Equal(["某作者"], lib.Items["作者"]);
        Assert.Equal(2, lib.Cards.Count);
        Assert.Single(lib.Cards, c => c.InTest);
    }
}
