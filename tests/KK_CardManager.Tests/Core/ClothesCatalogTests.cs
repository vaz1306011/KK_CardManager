using System.IO;
using System.IO.Compression;
using System.Text;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>找衣服的名稱和縮圖：模組的 CSV 清單、zipmod 裡直接放的 PNG 縮圖，以及找不到時的處理。</summary>
public sealed class ClothesCatalogTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>
    /// 假的 zipmod：上衣清單（CSV，前三行是類別、發布編號、清單路徑）、不是衣服的清單，
    /// 以及 Sideloader 允許的「資源包同名資料夾裡的 PNG」縮圖。
    /// </summary>
    private string ZipMod()
    {
        var path = _tmp["mod.zipmod"];
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "manifest.xml", "<manifest><guid>test.mod</guid></manifest>");
        Add(zip, "abdata/list/characustom/00_top.csv",
            "105\r\n0\r\nlist/characustom/00.unity3d\r\nID,Kind,Possess,Name,MainManifest,MainAB,MainData,ThumbAB,ThumbTex\r\n" +
            "123456,1,1,測試水手服,abdata,chara/top.unity3d,p_top,chara/thumb/test.unity3d,thumb_top\r\n" +
            "123457,0,1,沒有縮圖,abdata,chara/top.unity3d,p_top2,0,0\r\n");
        Add(zip, "abdata/list/characustom/01_face.csv",
            "0\r\n0\r\nlist/characustom/01.unity3d\r\nID,Kind,Name\r\n123456,0,不是衣服\r\n");
        var png = zip.CreateEntry("abdata/chara/thumb/test/thumb_top.png");
        using (var s = png.Open()) s.Write(FakeCard.Png);
        return path;
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
        w.Write(text);
    }

    [Fact]
    public void 讀模組的衣服清單()
    {
        var mod = ZipMod();
        var items = ClothesCatalog.LoadModLists(mod);

        Assert.Equal(new ClothesItem("測試水手服", 1, "chara/thumb/test.unity3d", "thumb_top", mod), items[(105, 123456)]);
        Assert.Equal("沒有縮圖", items[(105, 123457)].Name);
        Assert.False(items.ContainsKey((0, 123456)), "不是衣服的清單不要讀");
    }

    [Fact]
    public void 讀zipmod裡直接放的PNG縮圖()
    {
        var mod = ZipMod();
        using var catalog = new ClothesCatalog(_tmp["game"]);
        var items = ClothesCatalog.LoadModLists(mod);

        var thumb = catalog.Thumbnail(items[(105, 123456)]);
        Assert.NotNull(thumb);
        Assert.True(thumb.IsFrozen, "縮圖要 Freeze 才能交給 UI 執行緒");
        Assert.Null(catalog.Thumbnail(items[(105, 123457)]));
    }

    [Fact]
    public void 遊戲資料夾沒有清單和mods時找不到而不是出錯()
    {
        using var catalog = new ClothesCatalog(_tmp["game"]);
        Assert.Null(catalog.Find(new OutfitPart("上衣", 105, 1, null)));
        Assert.Null(catalog.Find(new OutfitPart("上衣", 105, 123456, "test.mod")));
        Assert.False(catalog.IsInstalled("test.mod"));
    }
}
