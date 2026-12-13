using System.IO;
using System.Text.Json.Nodes;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 在程式外（遊戲裡、檔案總管）的變更：比對快照找出刪除、修改、新增、搬動的卡，
/// 配合遊戲外掛留下的備份記成可以復原的動作。
/// </summary>
public sealed class LibrarySnapshotTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly CardHistory _history;
    private readonly GameBackups _backups;

    public LibrarySnapshotTests()
    {
        _history = new CardHistory(_tmp["history"]);
        _backups = new GameBackups(_tmp["game-backups"]);
    }

    public void Dispose() => _tmp.Dispose();

    /// <summary>照外掛的方式備份：時間-編號.png 和記著原本路徑的 .txt。</summary>
    private void GameBackup(string path, DateTime? utc = null)
    {
        Directory.CreateDirectory(_backups.Dir);
        var name = $"{(utc ?? DateTime.UtcNow).Ticks}-{Guid.NewGuid():N}";
        File.Copy(path, Path.Combine(_backups.Dir, name + ".png"));
        File.WriteAllText(Path.Combine(_backups.Dir, name + ".txt"), path);
    }

    /// <summary>從快照之後的變化做成一個程式外的動作並加進紀錄。</summary>
    private HistoryEntry Detect(Library lib, LibrarySnapshot old)
    {
        var changes = LibrarySnapshot.Diff(old, LibrarySnapshot.Take(lib.Root), _backups, _history.Blobs);
        var entry = new HistoryEntry { External = true, Description = LibrarySnapshot.Describe(changes), Root = lib.Root, Cards = changes };
        _history.Add(entry);
        return entry;
    }

    private List<string> Undo() => _history.Step(_history.Entries[_history.Position - 1], undo: true);

    private List<string> Redo() => _history.Step(_history.Entries[_history.Position], undo: false);

    private (Library Lib, Card Card) TaggedCard()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "甲");
        return (lib, card);
    }

    [Fact]
    public void 沒有變化時比對不出東西()
    {
        var (lib, _) = TaggedCard();
        var old = LibrarySnapshot.Take(lib.Root);
        Assert.Empty(LibrarySnapshot.Diff(old, LibrarySnapshot.Take(lib.Root), _backups, _history.Blobs));
    }

    [Fact]
    public void 遊戲刪掉的卡用外掛的備份放回所有位置()
    {
        var (lib, card) = TaggedCard();
        var paths = card.Paths.ToList();
        var old = LibrarySnapshot.Take(lib.Root);
        foreach (var p in paths)
        {
            GameBackup(p);
            File.Delete(p);
        }

        var entry = Detect(lib, old);
        Assert.Equal("在程式外刪除 1 張「KK_014000.png」", entry.Description);
        var change = Assert.Single(entry.Cards);
        Assert.Null(change.After);
        Assert.True(change.Before!.Stored);

        Assert.Empty(CardHistory.Conflicts(entry, undo: true));
        Assert.Empty(Undo());
        var re = Assert.Single(TestLibrary.Load(_tmp).Cards);
        Assert.Equal(paths.Order(), re.Paths.Order());
        Assert.Equal("春野 櫻", re.GameName);
        Assert.Single(re.Paths.Select(HardLink.GetKey).Distinct());

        Assert.Empty(Redo());
        Assert.Empty(TestLibrary.Load(_tmp).Cards);
    }

    [Fact]
    public void 只刪掉其中一個位置時從還在的位置補回來()
    {
        var (lib, card) = TaggedCard();
        var old = LibrarySnapshot.Take(lib.Root);
        File.Delete(card.Paths[1]);

        var entry = Detect(lib, old);
        Assert.StartsWith("在程式外搬動 1 張", entry.Description);
        Assert.Empty(Undo());
        Assert.Equal(2, Assert.Single(TestLibrary.Load(_tmp).Cards).Paths.Count);
    }

    [Fact]
    public void 遊戲覆寫的卡用外掛的備份改回原本的內容()
    {
        var (lib, card) = TaggedCard();
        var old = LibrarySnapshot.Take(lib.Root);
        // 遊戲存檔是直接覆寫原檔，所有硬連結一起變
        GameBackup(card.Paths[0]);
        File.WriteAllBytes(card.Paths[0], FakeCard.Chara("遊戲裡", "改的名字"));

        var entry = Detect(lib, old);
        Assert.StartsWith("在程式外修改 1 張", entry.Description);
        Assert.Empty(Undo());
        var re = Assert.Single(TestLibrary.Load(_tmp).Cards);
        Assert.Equal("春野 櫻", re.GameName);
        Assert.Equal(2, re.Paths.Count);
        Assert.Single(re.Paths.Select(HardLink.GetKey).Distinct());

        // 復原時備份了遊戲改的內容，可以重做回去
        Assert.Empty(Redo());
        Assert.Equal("遊戲裡 改的名字", Assert.Single(TestLibrary.Load(_tmp).Cards).GameName);
    }

    [Fact]
    public void 沒有備份的修改只能還原位置並先提醒()
    {
        var (lib, card) = TaggedCard();
        var old = LibrarySnapshot.Take(lib.Root);
        File.WriteAllBytes(card.Paths[0], FakeCard.Chara("遊戲裡", "改的名字"));
        File.Delete(card.Paths[1]);

        var entry = Detect(lib, old);
        Assert.True(Assert.Single(entry.Cards).Before!.ContentLost);
        Assert.Contains(CardHistory.Conflicts(entry, undo: true), c => c.Contains("沒有備份"));
        Assert.Empty(Undo());
        var re = Assert.Single(TestLibrary.Load(_tmp).Cards);
        Assert.Equal(2, re.Paths.Count);
        Assert.Equal("遊戲裡 改的名字", re.GameName);
    }

    [Fact]
    public void 程式外新增的卡復原時刪掉_重做時放回來()
    {
        var (lib, _) = TaggedCard();
        var old = LibrarySnapshot.Take(lib.Root);
        var added = _tmp.Write(@"UserData\chara\female\遊戲存的.png", FakeCard.Chara("新", "角色"));

        var entry = Detect(lib, old);
        Assert.Equal("在程式外新增 1 張「遊戲存的.png」", entry.Description);
        Assert.Empty(Undo());
        Assert.False(File.Exists(added));
        Assert.Empty(Redo());
        Assert.Equal("新 角色", CardReader.Read(added).Name);
    }

    [Fact]
    public void 同一個位置換成新檔案時當成修改()
    {
        var (lib, card) = TaggedCard();
        var path = card.Paths[0];
        var old = LibrarySnapshot.Take(lib.Root);
        foreach (var p in card.Paths) File.Delete(p);
        File.WriteAllBytes(path, FakeCard.Chara("換掉", "的卡"));

        var change = Assert.Single(LibrarySnapshot.Diff(old, LibrarySnapshot.Take(lib.Root), _backups, _history.Blobs));
        Assert.NotNull(change.Before);
        Assert.NotNull(change.After);
    }

    [Fact]
    public void 只用快照之後_同一個位置_大小相同的備份()
    {
        var (lib, card) = TaggedCard();
        var path = card.Paths[0];
        var size = new FileInfo(path).Length;
        var since = DateTime.UtcNow;
        GameBackup(path, since.AddMinutes(-10));                 // 快照之前的
        var other = _tmp.Write("other.png", FakeCard.Chara("別", "張"));
        GameBackup(other, since.AddMinutes(1));                   // 別的位置
        GameBackup(path, since.AddMinutes(2));                    // 這個才對
        GameBackup(path, since.AddMinutes(3));                    // 之後又存了一次，比較新

        var taken = _backups.Take([path], size, since);
        Assert.NotNull(taken);
        Assert.Contains(since.AddMinutes(2).Ticks.ToString(), taken);
        Assert.Null(_backups.Take([path], size + 1, since));
        // 拿走的備份不會再被比對到
        Assert.Equal(3, Directory.GetFiles(_backups.Dir, "*.txt").Length);
    }

    [Fact]
    public void 太舊的備份會清掉()
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        GameBackup(path, DateTime.UtcNow.AddDays(-30));
        GameBackup(path);
        _backups.Cleanup(TimeSpan.FromDays(14));
        Assert.Single(Directory.GetFiles(_backups.Dir, "*.png"));
        Assert.Single(Directory.GetFiles(_backups.Dir, "*.txt"));
    }

    /// <summary>存一份舊版格式的快照再讀回來：沒有版本欄位，識別碼是「0:檔案索引低 32 位元放在高位」。</summary>
    private LibrarySnapshot LegacySnapshot(string root)
    {
        var snap = LibrarySnapshot.Take(root);
        snap.Files = snap.Files.Values.ToDictionary(
            r => $"00000000:{(HardLink.GetKey(r.Paths[0]).Index & 0xFFFFFFFF) << 32:X16}");
        var dir = _tmp["snapshots"];
        snap.Save(dir, root);
        var file = Assert.Single(Directory.GetFiles(dir));
        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.True(json.Remove(nameof(LibrarySnapshot.Version)));
        File.WriteAllText(file, json.ToJsonString());
        return LibrarySnapshot.Load(dir, root)!;
    }

    [Fact]
    public void 舊版快照和沒變的資料夾比對不出東西()
    {
        var (lib, _) = TaggedCard();
        var old = LegacySnapshot(lib.Root);
        var now = LibrarySnapshot.Take(lib.Root);

        Assert.Equal(0, old.Version);
        Assert.NotEqual(old.Files.Keys.Order(), now.Files.Keys.Order());
        Assert.Empty(LibrarySnapshot.Diff(old, now, _backups, _history.Blobs));
    }

    [Fact]
    public void 舊版快照之後的變更照樣找得到()
    {
        var (lib, card) = TaggedCard();
        var old = LegacySnapshot(lib.Root);
        File.Delete(card.Paths[1]);
        _tmp.Write(@"UserData\chara\female\遊戲存的.png", FakeCard.Chara("新", "角色"));

        var entry = Detect(lib, old);
        Assert.Equal("在程式外新增 1 張、搬動 1 張", entry.Description);
    }

    [Fact]
    public void 快照存檔後讀回來一樣()
    {
        var (lib, _) = TaggedCard();
        var snap = LibrarySnapshot.Take(lib.Root);
        snap.Save(_tmp["snapshots"], lib.Root);
        var loaded = LibrarySnapshot.Load(_tmp["snapshots"], lib.Root);
        Assert.NotNull(loaded);
        Assert.Empty(LibrarySnapshot.Diff(loaded, snap, null, _history.Blobs));
        Assert.Null(LibrarySnapshot.Load(_tmp["snapshots"], _tmp["別的區塊"]));
    }
}
