using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;
using MessagePack;

namespace KK_CardManager.Tests.Core;

/// <summary>讀角色卡每套服裝用到的衣服。</summary>
public sealed class OutfitTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>KK 的 7 套服裝，第 n 套的上衣編號是 n + 1。</summary>
    private static byte[] KkCoordinate() =>
        FakeCard.Coordinate(Enumerable.Range(0, 7).Select(i => new[] { i + 1, 0, 0, 0, 0, 0, 0, 0, 0 }).ToArray());

    [Fact]
    public void 讀出KK每套服裝的名稱和衣服編號()
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻", coordinate: KkCoordinate()));
        var outfits = CardOutfits.Read(path);

        Assert.Equal(["校服（校內）", "校服（放學）", "運動服", "泳裝", "社團", "便服", "過夜"], outfits.Select(o => o.Name));
        Assert.All(outfits, o => Assert.True(o.FixedName));
        Assert.Equal(Enumerable.Range(1, 7), outfits.Select(o => o.Parts[0].Id));
        Assert.Equal(["上衣", "下身", "內衣", "內褲", "手套", "褲襪", "襪子", "室內鞋", "室外鞋"], outfits[0].Parts.Select(p => p.SlotName));
        Assert.Equal(105, outfits[0].Parts[0].Category);
        Assert.Null(outfits[0].Parts[0].ModGuid);
    }

    [Fact]
    public void KKS卡用KKS的服裝名稱()
    {
        var coordinate = FakeCard.Coordinate([1], [2], [3], [4]);
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻", sunshine: true, coordinate: coordinate));
        Assert.Equal(["便服", "泳裝", "睡衣", "浴巾"], CardOutfits.Read(path).Select(o => o.Name));
    }

    [Fact]
    public void MoreOutfits多出來的服裝用卡片取的名稱()
    {
        var coordinate = FakeCard.Coordinate(Enumerable.Range(0, 9).Select(i => new[] { i }).ToArray());
        var names = FakeCard.Bin(FakeCard.Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(1);
            w.Write(7);
            w.Write("女僕裝");
        }));
        var ext = FakeCard.Ext(("com.deathweasel.bepinex.moreoutfits", [("CoordinateNames", names)]));
        var outfits = CardOutfits.Read(_tmp.Write("a.png", FakeCard.Chara("春野", "櫻", coordinate: coordinate, ext: ext)));

        Assert.Equal("女僕裝", outfits[7].Name);
        Assert.False(outfits[7].FixedName, "MoreOutfits 的名稱屬於服裝，重排時要跟著服裝走");
        Assert.Equal("額外服裝 2", outfits[8].Name);
    }

    [Fact]
    public void Sideloader記錄的模組衣服()
    {
        var coordinate = FakeCard.Coordinate([0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 123456, 0, 0, 0, 0, 0, 0, 0]);
        var ext = FakeCard.Ext(("com.bepis.sideloader.universalautoresolver",
        [
            ("info", FakeCard.Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(2);
                w.Write(ResolveInfo("my.mod", 123456, "outfit1.ChaFileClothes.ClothesBot"));
                // 編號對不上的記錄不算
                w.Write(ResolveInfo("other.mod", 999, "outfit0.ChaFileClothes.ClothesTop"));
            })),
        ]));
        var outfits = CardOutfits.Read(_tmp.Write("a.png", FakeCard.Chara("春野", "櫻", coordinate: coordinate, ext: ext)));

        Assert.Equal("my.mod", outfits[1].Parts[1].ModGuid);
        Assert.Null(outfits[0].Parts[0].ModGuid);
    }

    internal static byte[] ResolveInfo(string guid, int slot, string property) => FakeCard.Pack((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(4);
        w.Write("ModID");
        w.Write(guid);
        w.Write("Slot");
        w.Write(slot);
        w.Write("Property");
        w.Write(property);
        w.Write("CategoryNo");
        w.Write(105);
    });

    [Fact]
    public void 沒有服裝資料的卡丟出例外()
    {
        var path = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        Assert.Throws<InvalidDataException>(() => CardOutfits.Read(path));
    }

    [Fact]
    public void 讀出各區塊的內容()
    {
        var coordinate = KkCoordinate();
        var (marker, blocks) = CharaCardEditor.ReadBlocks(FakeCard.Chara("春野", "櫻", coordinate: coordinate));
        Assert.Equal(CardReader.CharaMarker, marker);
        Assert.Equal(["Coordinate", "Custom", "Parameter", "Status"], blocks.Keys.Order());
        Assert.Equal(coordinate, blocks["Coordinate"].ToArray());
    }
}
