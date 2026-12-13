using System.IO;
using System.Text;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 歷史紀錄：每個動作做完、復原、重做後，資料夾（卡片位置、內容、網址、硬連結、最愛 junction、項目資料夾）
/// 都要和當時完全一樣。
/// </summary>
public sealed class CardHistoryTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private CardHistory _history;

    public CardHistoryTests() => _history = new CardHistory(_tmp["history"]);

    public void Dispose() => _tmp.Dispose();

    /// <summary>照 MainWindow.Record 的方式記錄一個動作。</summary>
    private HistoryEntry? Do(Library lib, string description, IEnumerable<Card> cards, Action action, bool content = false,
        params string?[] dirs)
    {
        var rec = _history.Begin(description, lib.Section.Name, lib.Root).Track(lib).Cards(cards, content).Dirs(dirs);
        action();
        return rec.Commit();
    }

    private List<string> Undo() => _history.Step(_history.Entries[_history.Position - 1], undo: true);

    private List<string> Redo() => _history.Step(_history.Entries[_history.Position], undo: false);

    /// <summary>
    /// 區塊資料夾的完整樣子：每個檔案的相對路徑、內容、網址、建立時間、唯讀，硬連結用編號表示（同一個檔案同一個編號），
    /// 資料夾和它的網址，junction 和它指向的地方。
    /// </summary>
    private string Fingerprint(Library lib)
    {
        var sb = new StringBuilder();
        var keys = new Dictionary<FileKey, int>();
        void Walk(DirectoryInfo dir)
        {
            foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 })
                         .OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(lib.Root, e.FullName);
                if (e is DirectoryInfo d)
                {
                    if (d.LinkTarget != null)
                    {
                        sb.AppendLine($"J {rel} -> {Path.GetRelativePath(lib.Root, HardLink.GetFinalPath(d.FullName))}");
                        continue;
                    }
                    sb.AppendLine($"D {rel} {SiteUrl.Read(d.FullName)}");
                    Walk(d);
                }
                else
                {
                    // 目錄列舉的資訊對其他硬連結可能是舊的，重新讀一次
                    var f = new FileInfo(e.FullName);
                    var key = HardLink.GetKey(f.FullName);
                    if (!keys.TryGetValue(key, out int id)) keys[key] = id = keys.Count;
                    sb.AppendLine($"F {rel} #{id} {BlobStore.HashOf(f.FullName)[..12]} {SiteUrl.Read(f.FullName)} {f.CreationTimeUtc.Ticks} {f.IsReadOnly}");
                }
            }
        }
        if (Directory.Exists(lib.Root)) Walk(new DirectoryInfo(lib.Root));
        return sb.ToString();
    }

    /// <summary>做動作前後、復原、重做、再復原，資料夾都要回到對應的樣子；也確認重新讀取後的區塊正常。</summary>
    private void RoundTrip(Library lib, Action act)
    {
        var before = Fingerprint(lib);
        act();
        var after = Fingerprint(lib);
        Assert.NotEqual(before, after);
        Assert.Empty(Undo());
        Assert.Equal(before, Fingerprint(lib));
        Assert.Empty(Redo());
        Assert.Equal(after, Fingerprint(lib));
        Assert.Empty(Undo());
        Assert.Equal(before, Fingerprint(lib));
        Assert.Empty(TestLibrary.Load(_tmp).Errors);
    }

    private Library Reload() => TestLibrary.Load(_tmp);

    [Fact]
    public void 加tag復原時連新建的項目資料夾一起拿掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        RoundTrip(lib, () => Do(lib, "加上作者", [card], () => lib.AddTag(card, lib.Cat("作者"), @"新作者\子項目")));
        Assert.False(Directory.Exists(Path.Combine(lib.CategoryDir(lib.Cat("作者")), "新作者")));
        Assert.True(Assert.Single(Reload().Cards).InTest);
    }

    [Fact]
    public void 拿掉最後一個tag自動放回new的也能復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        lib.SetInTest(card, false);
        RoundTrip(lib, () => Do(lib, "拿掉作者", [card], () => lib.RemoveTag(card, author, "甲")));
        var re = Assert.Single(Reload().Cards);
        Assert.Equal(["甲"], re.TagsOf("作者"));
        Assert.False(re.InTest);
    }

    [Fact]
    public void 最愛卡片和最愛項目復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        lib.AddTag(card, work, "某作品");
        RoundTrip(lib, () => Do(lib, "加入最愛", [card], () => lib.SetCardFavorite(card, true)));
        lib = Reload();
        work = lib.Cat("作品");
        RoundTrip(lib, () => Do(lib, "最愛項目", [], () => lib.SetItemFavorite(work, "某作品", true), dirs: lib.ItemFavoriteDir(work)));

        lib = Reload();
        work = lib.Cat("作品");
        lib.SetItemFavorite(work, "某作品", true);
        Do(lib, "移出最愛項目", [], () => lib.SetItemFavorite(work, "某作品", false), dirs: lib.ItemFavoriteDir(work));
        Undo();
        Assert.True(Reload().IsFavoriteItem("作品", "某作品"));
    }

    [Fact]
    public void 改檔名和只改大小寫都能復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp, "abc.png");
        lib.AddTag(card, lib.Cat("作者"), "甲");
        RoundTrip(lib, () => Do(lib, "改名", [card], () => lib.RenameFile(card, "新名字")));
        // 復原後重新讀取（程式也是這樣做）
        lib = Reload();
        card = Assert.Single(lib.Cards);
        RoundTrip(lib, () => Do(lib, "改大小寫", [card], () => lib.RenameFile(card, "ABC")));
        Assert.All(Assert.Single(Reload().Cards).Paths, p => Assert.Equal("abc.png", Path.GetFileName(p)));
    }

    [Fact]
    public void 改寫內容的動作復原後內容_建立時間和硬連結都和原本一樣()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "甲");
        File.SetCreationTimeUtc(card.Paths[0], new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        RoundTrip(lib, () => Do(lib, "改角色名稱", [card], () => lib.RenameChara(card, "佐藤", "花子"), content: true));
        var re = Assert.Single(Reload().Cards);
        Assert.Equal("春野 櫻", re.GameName);
        Assert.Equal(2, re.Paths.Count);
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), re.Imported.ToUniversalTime());

        Redo();
        Assert.Equal("佐藤 花子", Assert.Single(Reload().Cards).GameName);
    }

    [Fact]
    public void 唯讀的卡改寫內容也能復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "甲");
        new FileInfo(card.Paths[0]).IsReadOnly = true;
        RoundTrip(lib, () => Do(lib, "轉成 KKS", [card], () => lib.ConvertGame(card, true), content: true));
        Assert.True(new FileInfo(Assert.Single(Reload().Cards).Paths[0]).IsReadOnly);
    }

    [Fact]
    public void 刪除卡片後從備份放回所有位置()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "甲");
        lib.SetCardFavorite(card, true);
        lib.SetCardUrl(card, "https://example.com/a");
        var before = Fingerprint(lib);
        Do(lib, "刪除", [card], () => lib.Delete(card), content: true);
        Assert.Empty(Reload().Cards);

        Assert.Empty(Undo());
        Assert.Equal(before, Fingerprint(lib));
        var re = Assert.Single(Reload().Cards);
        Assert.Equal("https://example.com/a", re.Url);
        Assert.True(re.IsFavorite);

        Assert.Empty(Redo());
        Assert.Empty(Reload().Cards);
    }

    [Fact]
    public void 匯入復原時刪掉_重做時放回來()
    {
        var lib = Reload();
        var src = _tmp.Write(@"download\a.png", FakeCard.Chara("春野", "櫻"));
        var before = Fingerprint(lib);
        var rec = _history.Begin("匯入", lib.Section.Name, lib.Root).Track(lib);
        var (card, isNew) = lib.Import(src);
        Assert.True(isNew);
        rec.Created(card);
        rec.Cards([card]);
        lib.AddTag(card, lib.Cat("作者"), "甲");
        var entry = rec.Commit();
        Assert.NotNull(entry);
        var change = Assert.Single(entry.Cards);
        Assert.Null(change.Before);
        var after = Fingerprint(lib);

        Assert.Empty(Undo());
        Assert.Equal(before, Fingerprint(lib));
        Assert.Empty(Reload().Cards);
        Assert.Empty(Redo());
        Assert.Equal(after, Fingerprint(lib));
    }

    [Fact]
    public void 刪除項目復原時資料夾_網址_最愛項目和卡片都回來()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, @"要刪的\子資料夾");
        lib.SetInTest(card, false);
        lib.SetItemUrl(author, "要刪的", "https://example.com/author");
        lib.SetItemFavorite(author, "要刪的", true);
        RoundTrip(lib, () => Do(lib, "刪除項目", lib.CardsInItem(author, "要刪的"),
            () => lib.DeleteItem(author, "要刪的"), dirs: lib.CategoryDir(author)));
        var re = Reload();
        Assert.True(re.IsFavoriteItem("作者", "要刪的"));
        Assert.Equal("https://example.com/author", re.GetItemUrl(re.Cat("作者"), "要刪的"));
    }

    [Fact]
    public void 類別資料夾改名後_紀錄換成新路徑_復原作用在新資料夾()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        var oldDir = lib.CategoryDir(work);
        Do(lib, "加上作品", [card], () => lib.AddTag(card, work, "乙"), dirs: oldDir);

        CategoryRename.Rename(lib.Section, lib.Root, work, "系列");
        var newDir = lib.CategoryDir(work);
        _history.MovePaths([oldDir], newDir);
        Assert.All(_history.Entries.SelectMany(e => e.Cards).SelectMany(c => new[] { c.Before, c.After })
            .Where(s => s != null).SelectMany(s => s!.Paths), p => Assert.DoesNotContain(@"\作品\", p));

        Assert.Empty(Undo());
        Assert.False(File.Exists(Path.Combine(newDir, "乙", card.FileName)));
        Assert.False(Directory.Exists(oldDir));
    }

    [Fact]
    public void 新增子分類復原時拿掉新建的資料夾()
    {
        var (lib, _) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        RoundTrip(lib, () => Do(lib, "新增子分類", [], () => lib.CreateItem(work, null, @"#遊戲\某作品"),
            dirs: lib.CategoryDir(work)));
    }

    [Fact]
    public void 項目改名復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var work = lib.Cat("作品");
        lib.AddTag(card, work, @"#遊戲\舊名");
        lib.SetItemFavorite(work, @"#遊戲\舊名", true);
        RoundTrip(lib, () => Do(lib, "改名", lib.CardsInItem(work, @"#遊戲\舊名"),
            () => lib.RenameItem(work, @"#遊戲\舊名", "新名"), dirs: lib.CategoryDir(work)));
        Assert.True(Reload().IsFavoriteItem("作品", @"#遊戲\舊名"));
    }

    [Fact]
    public void 設定網站復原時拿掉存的網址()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp, "abc.png");
        RoundTrip(lib, () => Do(lib, "設定網站", [card], () => lib.SetCardUrl(card, "example.com/x")));
        Assert.Null(SiteUrl.Read(card.Paths[0]));
        Assert.Null(Assert.Single(Reload().Cards).Url);
    }

    [Fact]
    public void 項目網站設定和清除都能復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        lib.AddTag(card, author, "甲");
        RoundTrip(lib, () => Do(lib, "設定項目網站", [], () => lib.SetItemUrl(author, "甲", "https://example.com/a"),
            dirs: lib.CategoryDir(author)));
        lib.SetItemUrl(author, "甲", "https://example.com/a");
        RoundTrip(lib, () => Do(lib, "清除項目網站", [], () => lib.SetItemUrl(author, "甲", ""),
            dirs: lib.CategoryDir(author)));
    }

    [Fact]
    public void 還沒做完的動作先備份的內容不會被其他動作清掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var before = Fingerprint(lib);
        var rec = _history.Begin("刪除", lib.Section.Name, lib.Root).Track(lib).Cards([card], content: true);
        // 例如在背景比對出程式外的變更，加進紀錄時會清理沒用到的備份
        _history.Add(new HistoryEntry { Description = "別的動作" });
        lib.Delete(card);
        Assert.NotNull(rec.Commit());

        Assert.Empty(Undo());
        Assert.Equal(before, Fingerprint(lib));
    }

    [Fact]
    public void 取消的動作不記_備份之後會清掉()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var rec = _history.Begin("刪除", lib.Section.Name, lib.Root).Track(lib).Cards([card], content: true);
        Assert.NotEmpty(Directory.GetFiles(_history.Blobs.Dir));
        rec.Cancel();
        lib.AddTag(card, lib.Cat("作者"), "甲"); // 取消後新建的資料夾不再記錄
        Assert.Empty(_history.Entries);
        _history.Add(new HistoryEntry { Description = "別的動作" });
        Assert.Empty(Directory.GetFiles(_history.Blobs.Dir));
    }

    [Fact]
    public void 讀取紀錄是複製一份()
    {
        _history.Add(new HistoryEntry { Description = "a" });
        var (entries, position) = _history.Read();
        _history.Add(new HistoryEntry { Description = "b" });
        Assert.Single(entries);
        Assert.Equal(1, position);
        Assert.Equal(2, _history.Read().Position);
    }

    [Fact]
    public void 沒有改到東西的動作不記()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        Assert.Null(Do(lib, "什麼都沒做", [card], () => { }));
        Assert.Empty(_history.Entries);
    }

    [Fact]
    public void 最多保留20個動作_新動作會丟掉可以重做的動作()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var author = lib.Cat("作者");
        for (int i = 0; i < 25; i++) Do(lib, $"動作 {i}", [card], () => lib.AddTag(card, author, $"作者{i}"));
        Assert.Equal(CardHistory.MaxEntries, _history.Entries.Count);
        Assert.Equal("動作 5", _history.Entries[0].Description);
        Assert.Equal(20, _history.Position);

        Undo();
        Undo();
        Assert.True(_history.CanRedo);
        Do(lib, "新的動作", [card], () => lib.SetCardFavorite(card, true));
        Assert.False(_history.CanRedo);
        Assert.Equal("新的動作", _history.Entries[^1].Description);
        Assert.Equal(_history.Entries.Count, _history.Position);
    }

    [Fact]
    public void 重開程式後紀錄還在而且可以復原()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var before = Fingerprint(lib);
        Do(lib, "改角色名稱", [card], () => lib.RenameChara(card, "佐藤", "花子"), content: true);
        Do(lib, "加作者", [card], () => lib.AddTag(card, lib.Cat("作者"), "甲"));

        _history = new CardHistory(_tmp["history"]);
        Assert.Equal(["改角色名稱", "加作者"], _history.Entries.Select(e => e.Description));
        Assert.Equal(2, _history.Position);
        foreach (var (entry, undo) in _history.StepsTo(0)) Assert.Empty(_history.Step(entry, undo));
        Assert.Equal(before, Fingerprint(lib));
    }

    [Fact]
    public void 回到某個動作之前的步驟順序()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        for (int i = 0; i < 4; i++) Do(lib, $"動作 {i}", [card], () => lib.AddTag(card, lib.Cat("作者"), $"作者{i}"));
        Assert.Equal([("動作 3", true), ("動作 2", true), ("動作 1", true)],
            _history.StepsTo(1).Select(s => (s.Entry.Description, s.Undo)));
        foreach (var (e, u) in _history.StepsTo(1)) _history.Step(e, u);
        Assert.Equal([("動作 1", false), ("動作 2", false)], _history.StepsTo(3).Select(s => (s.Entry.Description, s.Undo)));
        Assert.Throws<InvalidOperationException>(() => _history.Step(_history.Entries[3], undo: false));
    }

    [Fact]
    public void 之後又被改過的卡復原前會列出來()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        var entry = Do(lib, "加作者", [card], () => lib.AddTag(card, lib.Cat("作者"), "甲"))!;
        Assert.Empty(CardHistory.Conflicts(entry, undo: true));

        File.WriteAllBytes(card.Paths[0], FakeCard.Chara("別人", "改的"));
        Assert.Single(CardHistory.Conflicts(entry, undo: true));

        File.Delete(card.Paths[1]);
        Assert.Single(CardHistory.Conflicts(entry, undo: true));
    }

    [Fact]
    public void 復原後備份會保留到不再需要()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        Do(lib, "第一次改名", [card], () => lib.RenameChara(card, "佐藤", "花子"), content: true);
        Do(lib, "第二次改名", [card], () => lib.RenameChara(card, "鈴木", "一郎"), content: true);
        Assert.Equal(2, Directory.GetFiles(_history.Blobs.Dir).Length);
        Undo();
        // 復原時把改之後的內容也存起來，重做才放得回去
        Assert.Equal(3, Directory.GetFiles(_history.Blobs.Dir).Length);
        lib = Reload();
        card = Assert.Single(lib.Cards);
        Do(lib, "加作者", [card], () => lib.AddTag(card, lib.Cat("作者"), "甲"));
        // 新動作丟掉了可以重做的動作，只剩第一次改名前的備份
        Assert.Single(Directory.GetFiles(_history.Blobs.Dir));
    }

    [Fact]
    public void 備份超過容量時丟掉最舊的動作()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        _history.MaxBytes = new FileInfo(card.Paths[0]).Length + 10;
        Do(lib, "第一次", [card], () => lib.RenameChara(card, "甲", "一"), content: true);
        Do(lib, "第二次", [card], () => lib.RenameChara(card, "乙", "二"), content: true);
        Assert.Equal("第二次", Assert.Single(_history.Entries).Description);
    }

    [Fact]
    public void 紀錄檔壞掉時從頭開始()
    {
        Directory.CreateDirectory(_tmp["history"]);
        File.WriteAllText(_tmp[@"history\history.json"], "{壞掉");
        var history = new CardHistory(_tmp["history"]);
        Assert.Empty(history.Entries);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void 拿掉網址()
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        var time = File.GetLastWriteTimeUtc(path);
        SiteUrl.Write(path, "https://example.com");
        SiteUrl.Remove(path);
        Assert.Null(SiteUrl.Read(path));
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        SiteUrl.Remove(path); // 沒有存網址時不做事
    }
}
