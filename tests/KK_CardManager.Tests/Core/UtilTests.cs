using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

public sealed class FileUtilTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void 同名時加上編號()
    {
        Assert.Equal(_tmp["a.png"], FileUtil.FreePath(_tmp.Path, "a.png"));
        _tmp.Write("a.png", [1]);
        _tmp.Write("a (2).png", [2]);
        Assert.Equal(_tmp["a (3).png"], FileUtil.FreePath(_tmp.Path, "a.png"));
        // 指定可沿用的既有檔案
        Assert.Equal(_tmp["a (2).png"], FileUtil.FreePath(_tmp.Path, "a.png", p => p.EndsWith("(2).png")));
    }

    [Theory]
    [InlineData("作者", "作者")]
    [InlineData(" #遊戲 / 某作品 ", @"#遊戲\某作品")]
    [InlineData(@"a\\b//c", @"a\b\c")]
    public void 項目名稱整理分層(string input, string expected) =>
        Assert.Equal(expected, FileUtil.CheckItemPath(input));

    [Theory]
    [InlineData("")]
    [InlineData(" / ")]
    [InlineData("a:b")]
    [InlineData("a/..")]
    [InlineData("結尾是點.")]
    public void 不能當資料夾名稱的項目名稱(string input) =>
        Assert.Throws<InvalidOperationException>(() => FileUtil.CheckItemPath(input));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(15 * 1024 + 512, "15.5 KB")]
    [InlineData(150L * 1024 * 1024, "150 MB")]
    public void 檔案大小文字(long bytes, string expected) => Assert.Equal(expected, FileUtil.FormatSize(bytes));

    [Fact]
    public void 比較檔案內容()
    {
        var a = _tmp.Write("a", new byte[100_000]);
        var b = _tmp.Write("b", new byte[100_000]);
        var bytes = new byte[100_000];
        bytes[^1] = 1;
        var c = _tmp.Write("c", bytes);
        Assert.True(FileUtil.SameContent(a, b));
        Assert.False(FileUtil.SameContent(a, c));
        Assert.False(FileUtil.SameContent(a, _tmp.Write("d", [0])));
    }

    [Fact]
    public void 唯讀檔案暫時拿掉唯讀再設回()
    {
        var p = _tmp.Write("a", [1]);
        File.SetAttributes(p, FileAttributes.ReadOnly);
        FileUtil.WithWritable(p, () => File.WriteAllBytes(p, [2]));
        Assert.Equal([2], File.ReadAllBytes(p));
        Assert.True(File.GetAttributes(p).HasFlag(FileAttributes.ReadOnly));
    }
}

public sealed class SiteUrlTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Theory]
    [InlineData("KK_014000.png", "https://db.bepis.moe/koikatsu/view/014000")]
    [InlineData("kk_5_abc.png", "https://db.bepis.moe/koikatsu/view/5")]
    [InlineData("125552181_p4.png", "https://www.pixiv.net/artworks/125552181")]
    [InlineData("角色.png", null)]
    [InlineData("KK_abc.png", null)]
    public void 依檔名比對網站(string fileName, string? expected) => Assert.Equal(expected, SiteUrl.Match(fileName));

    [Theory]
    [InlineData("  ", "")]
    [InlineData("example.com/a", "https://example.com/a")]
    [InlineData("http://example.com", "http://example.com")]
    public void 整理輸入的網址(string input, string expected) => Assert.Equal(expected, SiteUrl.Normalize(input));

    [Theory]
    [InlineData("file:///C:/Windows/notepad.exe")]
    [InlineData("javascript://alert(1)")]
    public void 只接受http網址(string input) =>
        Assert.Throws<InvalidOperationException>(() => SiteUrl.Normalize(input));

    [Theory]
    [InlineData(null, "前往網站")]
    [InlineData("https://www.pixiv.net/artworks/1", "前往 pixiv")]
    [InlineData("https://db.bepis.moe/koikatsu/view/1", "前往 BepisDB")]
    [InlineData("https://example.com/x", "前往網站（example.com）")]
    public void 前往網站選單文字(string? url, string expected) => Assert.Equal(expected, SiteUrl.OpenMenuHeader(url));

    [Fact]
    public void 網址存在檔案上且不改修改時間()
    {
        var p = _tmp.Write("a.png", [1]);
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(p, time);
        Assert.Null(SiteUrl.Read(p));

        SiteUrl.Write(p, "https://example.com/");
        Assert.Equal("https://example.com/", SiteUrl.Read(p));
        Assert.Equal(time, File.GetLastWriteTimeUtc(p));

        // 清除過的是空字串，和沒存過不同
        SiteUrl.Write(p, "");
        Assert.Equal("", SiteUrl.Read(p));
    }

    [Fact]
    public void 存了不是網址的內容當作沒存過()
    {
        var p = _tmp.Write("a.png", [1]);
        SiteUrl.Write(p, @"C:\Windows\notepad.exe");
        Assert.Null(SiteUrl.Read(p));
    }
}
