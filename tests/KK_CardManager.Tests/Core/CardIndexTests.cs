using System.IO;
using System.Runtime.InteropServices;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>掃描快取：沒變的卡不打開，任何改法下次掃描（包含下次開程式）都要看得出來。</summary>
public sealed class CardIndexTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>一張有兩個位置（new 和某作者）的角色卡。</summary>
    private (Library Lib, string A, string B) TwoLinks()
    {
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        lib.AddTag(card, lib.Cat("作者"), "某作者");
        lib.SetInTest(card, true);
        Assert.Equal(2, card.Paths.Count);
        Scan(lib.Root);
        return (lib, card.Paths[0], card.Paths[1]);
    }

    private static CardIndex Scan(string root)
    {
        var index = CardIndex.Scan(root);
        foreach (var f in index.Files) index.Details(f, chara: true);
        index.Save();
        return index;
    }

    private Card Reload() => Assert.Single(TestLibrary.Load(_tmp).Cards);

    /// <summary>改寫內容但大小和修改時間都和原本一樣。</summary>
    private static void Rewrite(string path, string last, string first)
    {
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, FakeCard.Chara(last, first));
        File.SetLastWriteTimeUtc(path, time);
    }

    [Fact]
    public void 沒有變化時不打開任何卡()
    {
        var (lib, _, _) = TwoLinks();
        Assert.Equal(0, Scan(lib.Root).Opened);
        Assert.Equal("春野 櫻", Reload().GameName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void 從任一個位置改內容都看得出來(int which)
    {
        var (lib, a, b) = TwoLinks();
        var path = which == 0 ? a : b;
        var size = new FileInfo(path).Length;
        Rewrite(path, "夏野", "葵");
        Assert.Equal(size, new FileInfo(path).Length);
        Assert.Equal(1, Scan(lib.Root).Opened);
        Assert.Equal("夏野 葵", Reload().GameName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void 改了之後把那個位置刪掉也看得出來(int which)
    {
        var (lib, a, b) = TwoLinks();
        var (path, other) = which == 0 ? (a, b) : (b, a);
        File.WriteAllBytes(path, FakeCard.Chara("夏野", "向日葵"));
        var size = new FileInfo(path).Length;
        File.Delete(path);
        var file = Assert.Single(Scan(lib.Root).Files);
        Assert.Equal(other, file.Path);
        Assert.Equal(size, file.Size);
        Assert.Equal("夏野 向日葵", Reload().GameName);
    }

    [Fact]
    public void 先不當角色卡讀過_之後當角色卡讀時重新讀角色名()
    {
        var (lib, _) = TestLibrary.WithOneCard(_tmp);
        var index = CardIndex.Scan(lib.Root);
        var file = Assert.Single(index.Files);
        Assert.Null(index.Details(file, chara: false).Name);
        index.Save();

        index = CardIndex.Scan(lib.Root);
        Assert.Equal("春野 櫻", index.Details(Assert.Single(index.Files), chara: true).Name);
    }

    [Fact]
    public void 網址改了看得出來()
    {
        var (lib, _, _) = TwoLinks();
        lib.SetCardUrl(Reload(), "example.com/a");
        Assert.Equal("https://example.com/a", Reload().Url);
        lib.SetCardUrl(Reload(), "example.com/b");
        Assert.Equal("https://example.com/b", Reload().Url);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void 唯讀改了看得出來(int which)
    {
        var (lib, a, b) = TwoLinks();
        File.SetAttributes(which == 0 ? a : b, FileAttributes.ReadOnly);
        Assert.All(Scan(lib.Root).Files, f => Assert.True(f.ReadOnly));
    }

    [Fact]
    public void 同一個位置換成另一個檔案看得出來()
    {
        var (lib, a, b) = TwoLinks();
        File.Delete(b);
        File.WriteAllBytes(b, FakeCard.Chara("冬野", "椿"));
        Scan(lib.Root);
        var cards = TestLibrary.Load(_tmp).Cards;
        Assert.Equal(["冬野 椿", "春野 櫻"], cards.Select(c => c.GameName!).Order(StringComparer.Ordinal));
        Assert.All(cards, c => Assert.Single(c.Paths));
    }

    [Fact]
    public void 新增和改檔名看得出來()
    {
        var (lib, a, _) = TwoLinks();
        var renamed = Path.Combine(Path.GetDirectoryName(a)!, "改名.png");
        File.Move(a, renamed);
        var added = Path.Combine(lib.InboxDir, "新的.png");
        File.WriteAllBytes(added, FakeCard.Chara("秋野", "楓"));
        var files = Scan(lib.Root).Files;
        Assert.Contains(files, f => f.Path == renamed);
        Assert.Contains(files, f => f.Path == added);
        Assert.DoesNotContain(files, f => f.Path == a);
        Assert.Equal(2, TestLibrary.Load(_tmp).Cards.Count);
    }

    [Fact]
    public void 快取檔壞掉時重新讀()
    {
        var (lib, _, _) = TwoLinks();
        // 只動這個區塊的：快取資料夾是所有測試共用的，別的測試可能正在寫它們自己的
        var cache = CardIndex.CacheFileFor(lib.Root);
        Assert.True(File.Exists(cache));
        File.WriteAllText(cache, "壞掉");
        Assert.Equal("春野 櫻", Reload().GameName);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, IntPtr name, int nameSize, out uint serial,
        out uint maxComponent, out uint flags, IntPtr fileSystem, int fileSystemSize);

    [Fact]
    public void 識別碼是磁碟序號和完整的檔案索引()
    {
        var path = _tmp.Write(Path.Combine("one", "a.png"), [1]);
        Assert.True(GetVolumeInformationW(Path.GetPathRoot(path)!, IntPtr.Zero, 0, out var serial, out _, out _, IntPtr.Zero, 0));
        // 資料夾清單是另一個 API，拿到的檔案索引要一樣
        var entry = Assert.Single(DirectoryScan.Png(_tmp["one"]));

        Assert.Equal(new FileKey(serial, entry.Index), HardLink.GetKey(path));
    }

    [Fact]
    public void 列出的檔案和識別碼跟逐一打開一樣()
    {
        var root = _tmp["root"];
        var a = _tmp.Write(Path.Combine("root", "a.PNG"), [1]);
        var b = _tmp.Write(Path.Combine("root", "子資料夾 %&", "深", "b.png"), [1, 2]);
        _tmp.Write(Path.Combine("root", "c.txt"), [1]);
        var hidden = _tmp.Write(Path.Combine("root", "hidden.png"), [1]);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        _tmp.Write(Path.Combine("outside", "d.png"), [1]);
        HardLink.CreateJunction(Path.Combine(root, "link"), _tmp["outside"]);
        // 夠多檔案，一次 API 呼叫列不完
        for (int i = 0; i < 1000; i++) _tmp.Write(Path.Combine("root", "many", $"很長的檔案名稱 {i:0000}.png"), [1]);

        var entries = DirectoryScan.Png(root);

        Assert.Equal(1002, entries.Count);
        Assert.Contains(entries, e => e.Path == a);
        Assert.Contains(entries, e => e.Path == b && e.Size == 2);
        var volume = HardLink.GetVolume(root);
        Assert.All(entries, e => Assert.Equal(HardLink.GetKey(e.Path), HardLink.KeyOfFileId(volume, e.Index)));
    }
}
