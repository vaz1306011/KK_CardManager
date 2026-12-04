using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>讀卡片種類、角色名，以及改姓名、KK ⇄ KKS 轉換。</summary>
public sealed class CardFileTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void 讀出KK角色卡()
    {
        var info = CardReader.Read(_tmp.Write("a.png", FakeCard.Chara("春野", "櫻")));
        Assert.Equal(new CardInfo(CardType.Chara, "春野 櫻", false), info);
    }

    [Fact]
    public void 讀出KKS角色卡()
    {
        var info = CardReader.Read(_tmp.Write("a.png", FakeCard.Chara("春野", "櫻", sunshine: true)));
        Assert.Equal(new CardInfo(CardType.Chara, "春野 櫻", true), info);
    }

    [Fact]
    public void 讀出場景卡()
    {
        Assert.Equal(CardType.Scene, CardReader.Read(_tmp.Write("a.png", FakeCard.Scene())).Type);
    }

    [Fact]
    public void 一般圖片和壞掉的檔案當成未知()
    {
        Assert.Equal(CardType.Unknown, CardReader.Read(_tmp.Write("png.png", FakeCard.Png)).Type);
        Assert.Equal(CardType.Unknown, CardReader.Read(_tmp.Write("txt.png", "hello"u8.ToArray())).Type);
        Assert.Equal(CardType.Unknown, CardReader.Read(_tmp["不存在.png"]).Type);
    }

    [Theory]
    [InlineData("佐藤", "花子")]
    [InlineData("", "很長很長很長很長很長很長很長很長很長很長很長很長的名字")]
    public void 改姓名後其他資料不變(string last, string first)
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        CharaCardEditor.Write(path, last, first);

        Assert.Equal((last, first), CharaCardEditor.Read(path));
        Assert.Equal(CardType.Chara, CardReader.Read(path).Type);
        // 改回原本的姓名要和原檔完全相同（Parameter 後面區塊的位置有正確調整）
        CharaCardEditor.Write(path, "春野", "櫻");
        Assert.Equal(FakeCard.Chara("春野", "櫻"), File.ReadAllBytes(path));
    }

    [Fact]
    public void 改姓名不會斷開硬連結()
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        var link = _tmp["b.png"];
        HardLink.Create(link, path);
        CharaCardEditor.Write(path, "佐藤", "花子");
        Assert.Equal(("佐藤", "花子"), CharaCardEditor.Read(link));
    }

    [Fact]
    public void KK和KKS互轉後轉回來和原檔相同()
    {
        var original = FakeCard.Chara("春野", "櫻");
        var path = _tmp.Write("a.png", original);

        CharaCardEditor.ConvertGame(path, toSunshine: true);
        Assert.Equal(FakeCard.Chara("春野", "櫻", sunshine: true), File.ReadAllBytes(path));
        Assert.True(CardReader.Read(path).IsSunshine);

        CharaCardEditor.ConvertGame(path, toSunshine: false);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void 已經是目標種類或版本不對時不轉換也不改檔案()
    {
        var kks = FakeCard.Chara("春野", "櫻", sunshine: true);
        var path = _tmp.Write("kks.png", kks);
        Assert.ThrowsAny<Exception>(() => CharaCardEditor.ConvertGame(path, toSunshine: true));
        Assert.Equal(kks, File.ReadAllBytes(path));

        var odd = FakeCard.Chara("春野", "櫻", paramVersion: "0.0.4");
        var oddPath = _tmp.Write("odd.png", odd);
        Assert.ThrowsAny<Exception>(() => CharaCardEditor.ConvertGame(oddPath, toSunshine: true));
        Assert.Equal(odd, File.ReadAllBytes(oddPath));
    }

    [Fact]
    public void 不是角色卡不能改姓名()
    {
        var path = _tmp.Write("scene.png", FakeCard.Scene());
        Assert.ThrowsAny<Exception>(() => CharaCardEditor.Write(path, "a", "b"));
        Assert.Equal(FakeCard.Scene(), File.ReadAllBytes(path));
    }
}
