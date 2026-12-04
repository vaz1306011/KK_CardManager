using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;
using MessagePack;
using MessagePack.Resolvers;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 重排服裝順序：整套服裝連同飾品搬到新位置，外掛依服裝存的資料也跟著改編號，
/// 換回原本的順序要得到和原檔完全相同的檔案。
/// </summary>
public sealed class OutfitReorderTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>第 1 套和第 4 套對調（order[新位置] = 原本的服裝編號）。</summary>
    private static readonly int[] Swap14 = [3, 1, 2, 0, 4, 5, 6];

    private static readonly MessagePackSerializerOptions Lz4 =
        MessagePackSerializerOptions.Standard.WithResolver(ContractlessStandardResolver.Instance)
            .WithCompression(MessagePackCompression.Lz4Block);

    /// <summary>7 套服裝，第 n 套的上衣編號是 n + 1；目前穿第 4 套。</summary>
    private static byte[] Coordinate() =>
        FakeCard.Coordinate(Enumerable.Range(0, 7).Select(i => new[] { i + 1, 0, 0, 0, 0, 0, 0, 0, 0 }).ToArray());

    private static byte[] Card(byte[]? ext = null) =>
        FakeCard.Chara("春野", "櫻", coordinate: Coordinate(), ext: ext, status: FakeCard.Status(3));

    private static byte[] Pack(FakeCard.WriteFn write) => FakeCard.Pack(write);

    /// <summary>ABMX 的一組調整值：縮放、長度、位移、旋轉。</summary>
    private static object[] Modifier(float v) => [new[] { v, v, v }, v, new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }];

    /// <summary>卡片裡各種外掛依服裝存的資料（都和第 1、4 套有關，對調後要跟著換）。</summary>
    private static byte[] PluginData() => FakeCard.Ext(
        ("com.bepis.sideloader.universalautoresolver",
        [
            ("info", Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(2);
                w.Write(OutfitTests.ResolveInfo("top.mod", 4, "outfit3.ChaFileClothes.ClothesTop"));
                w.Write(OutfitTests.ResolveInfo("acc.mod", 9, "outfit0.accessory0.ChaFileAccessory.ChaFileAccessory.PartsInfo"));
            })),
        ]),
        ("moreAccessories",
        [
            ("additionalAccessories", Pack((ref MessagePackWriter w) =>
                w.Write("<additionalAccessories version=\"1.1.0\"><accessorySet type=\"0\"><accessory/></accessorySet><accessorySet type=\"3\"/></additionalAccessories>"))),
        ]),
        // 鍵固定寫成 4 位元組整數的外掛
        ("KCOX",
        [
            ("Overlays", FakeCard.Bin(Pack((ref MessagePackWriter w) =>
            {
                w.WriteMapHeader(2);
                w.WriteInt32(0);
                w.Write("第1套的貼圖");
                w.WriteInt32(3);
                w.Write("第4套的貼圖");
            }))),
        ]),
        ("com.deathweasel.bepinex.materialeditor",
        [
            ("MaterialColorPropertyList", FakeCard.Bin(Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(2);
                foreach (var objectType in new[] { 1, 3 }) // 衣服、頭髮（頭髮不分服裝，不能改）
                {
                    w.WriteMapHeader(2);
                    w.Write("ObjectType");
                    w.Write(objectType);
                    w.Write("CoordinateIndex");
                    w.Write(3);
                }
            }))),
        ]),
        ("org.njaecha.plugins.objimport", [("slots3", FakeCard.Bin(Pack((ref MessagePackWriter w) => w.WriteArrayHeader(0))))]),
        ("org.njaecha.plugins.dbde", [("AccessoryEdits0", FakeCard.Bin(Pack((ref MessagePackWriter w) => w.WriteArrayHeader(0))))]),
        // 二維陣列 [服裝, 部位]：[列數, 欄數, [攤平的值]]
        ("nakay.kk.ChaAlphaMask",
        [
            ("SyncClothesKind", FakeCard.Bin(Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(3);
                w.Write(7);
                w.Write(2);
                w.WriteArrayHeader(14);
                for (int i = 0; i < 7; i++)
                for (int j = 0; j < 2; j++)
                    w.Write(i * 10 + j);
            }))),
        ]),
        ("com.jim60105.kk.charaoverlaysbasedoncoordinate",
        [
            ("IrisDisplaySideList", FakeCard.Bin(Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(7);
                for (int i = 0; i < 7; i++) w.Write(i);
            }))),
        ]),
        // 依服裝的調整只有 3 筆（比服裝少），另一根骨頭所有服裝共用一筆
        ("KKABMPlugin.ABMData",
        [
            ("boneData", FakeCard.Bin(MessagePackSerializer.Serialize<object>(new object[]
            {
                new object[] { "cf_j_hips", new object[] { Modifier(1.1f), Modifier(1.2f), Modifier(1.3f) }, false },
                new object[] { "cf_j_head", new object[] { Modifier(2f) }, false },
            }, Lz4))),
        ]));

    private static Dictionary<string, ReadOnlyMemory<byte>> Blocks(byte[] card) => CharaCardEditor.ReadBlocks(card).Blocks;

    /// <summary>某個外掛 data map 裡的值；是 bin 的話解開。</summary>
    private static MsgPackNode PluginValue(byte[] card, string plugin, string key)
    {
        var root = (MsgPackMap)MsgPackNode.Parse(Blocks(card)["KKEx"]);
        var data = (MsgPackMap)((MsgPackArray)root[plugin]!).Items[1];
        var value = data[key]!;
        return value.AsBinary() is { } bin ? MsgPackNode.Parse(bin) : value;
    }

    private static List<string> PluginKeys(byte[] card, string plugin)
    {
        var root = (MsgPackMap)MsgPackNode.Parse(Blocks(card)["KKEx"]);
        var data = (MsgPackMap)((MsgPackArray)root[plugin]!).Items[1];
        return data.Entries.Select(e => e.Key.AsString()!).ToList();
    }

    [Fact]
    public void 整套服裝連同飾品搬到新位置其他區塊不變()
    {
        var original = Card();
        var result = OutfitReorder.Apply(original, Swap14);

        var before = Blocks(original);
        var after = Blocks(result);
        var coordinates = Coordinates(before["Coordinate"]);
        Assert.Equal(Swap14.Select(i => coordinates[i]), Coordinates(after["Coordinate"]));
        foreach (var name in new[] { "Custom", "Parameter" })
            Assert.Equal(before[name].ToArray(), after[name].ToArray());

        var outfits = CardOutfits.Read(_tmp.Write("a.png", result));
        Assert.Equal([4, 2, 3, 1, 5, 6, 7], outfits.Select(o => o.Parts[0].Id));
    }

    private static List<byte[]> Coordinates(ReadOnlyMemory<byte> block) =>
        ((MsgPackArray)MsgPackNode.Parse(block)).Items.Select(i => i.AsBinary()!.Value.ToArray()).ToList();

    [Fact]
    public void 目前穿的服裝跟著換位置()
    {
        var result = OutfitReorder.Apply(Card(), Swap14);
        var status = (MsgPackMap)MsgPackNode.Parse(Blocks(result)["Status"]);
        Assert.Equal(0, status["coordinateType"]!.AsInt());
    }

    [Fact]
    public void 外掛依服裝存的資料跟著換()
    {
        var result = OutfitReorder.Apply(Card(PluginData()), Swap14);

        // Sideloader：屬性名稱開頭的服裝編號
        var infos = ((MsgPackArray)PluginValue(result, "com.bepis.sideloader.universalautoresolver", "info")).Items
            .Select(i => ((MsgPackMap)MsgPackNode.Parse(i.AsBinary()!.Value))["Property"]!.AsString()).ToList();
        Assert.Equal(["outfit0.ChaFileClothes.ClothesTop", "outfit3.accessory0.ChaFileAccessory.ChaFileAccessory.PartsInfo"], infos);
        var outfits = CardOutfits.Read(_tmp.Write("a.png", result));
        Assert.Equal("top.mod", outfits[0].Parts[0].ModGuid);

        // MoreAccessories：每套服裝一個 accessorySet
        Assert.Equal("<additionalAccessories version=\"1.1.0\"><accessorySet type=\"3\"><accessory/></accessorySet><accessorySet type=\"0\"/></additionalAccessories>",
            PluginValue(result, "moreAccessories", "additionalAccessories").AsString());

        // 以服裝編號為鍵的 map
        var overlays = (MsgPackMap)PluginValue(result, "KCOX", "Overlays");
        Assert.Equal([(3, "第1套的貼圖"), (0, "第4套的貼圖")], overlays.Entries.Select(e => (e.Key.AsInt(), e.Value.AsString())));

        // MaterialEditor 只改衣服和飾品的服裝編號
        var colors = (MsgPackArray)PluginValue(result, "com.deathweasel.bepinex.materialeditor", "MaterialColorPropertyList");
        Assert.Equal([0, 3], colors.Items.Select(i => ((MsgPackMap)i)["CoordinateIndex"]!.AsInt()));

        // 鍵名結尾是服裝編號
        Assert.Equal(["slots0"], PluginKeys(result, "org.njaecha.plugins.objimport"));
        Assert.Equal(["AccessoryEdits3"], PluginKeys(result, "org.njaecha.plugins.dbde"));

        // 二維陣列整列搬
        var mask = (MsgPackArray)((MsgPackArray)PluginValue(result, "nakay.kk.ChaAlphaMask", "SyncClothesKind")).Items[2];
        Assert.Equal([30, 31, 10, 11, 20, 21, 0, 1, 40, 41, 50, 51, 60, 61], mask.Items.Select(i => i.AsInt()));

        // 每套服裝一筆的陣列
        var iris = (MsgPackArray)PluginValue(result, "com.jim60105.kk.charaoverlaysbasedoncoordinate", "IrisDisplaySideList");
        Assert.Equal(Swap14.Cast<int?>(), iris.Items.Select(i => i.AsInt()));
    }

    [Fact]
    public void 外掛寫成4位元組的整數換完還是4位元組()
    {
        var result = OutfitReorder.Apply(Card(PluginData()), Swap14);
        var overlays = (MsgPackMap)PluginValue(result, "KCOX", "Overlays");
        Assert.All(overlays.Entries, e => Assert.Equal(MessagePackCode.Int32, ((MsgPackRaw)e.Key).Bytes.Span[0]));
    }

    [Fact]
    public void ABMX依服裝的調整照新順序排不夠的補空的調整值()
    {
        var result = OutfitReorder.Apply(Card(PluginData()), Swap14);
        var raw = PluginValue(result, "KKABMPlugin.ABMData", "boneData");
        // PluginValue 已經把 bin 解開一層，這裡是 LZ4 壓縮的資料，重新包起來給 MessagePack-CSharp 解壓縮
        var bones = (object[])MessagePackSerializer.Deserialize<object>(raw.ToBytes(), Lz4);

        var hips = (object[])((object[])bones[0])[1];
        Assert.Equal(7, hips.Length);
        Assert.Equal([1f, 1.2f, 1.3f, 1.1f, 1f, 1f, 1f], hips.Select(m => Convert.ToSingle(((object[])m)[1])));
        // 第 1 套原本沒有資料（ABMX 視為不調整），補上的是空的調整值：縮放 1、位移和旋轉 0
        var empty = (object[])hips[0];
        Assert.Equal([1f, 1f, 1f], ((object[])empty[0]).Select(Convert.ToSingle));
        Assert.Equal([0f, 0f, 0f], ((object[])empty[2]).Select(Convert.ToSingle));

        // 所有服裝共用一筆的不用動
        Assert.Single((object[])((object[])bones[1])[1]);
    }

    [Fact]
    public void 換回原本的順序和原檔完全相同()
    {
        var original = Card(PluginData());
        var path = _tmp.Write("a.png", original);

        OutfitReorder.ApplyToFile(path, Swap14);
        Assert.NotEqual(original, File.ReadAllBytes(path));
        OutfitReorder.ApplyToFile(path, Swap14);
        // ABMX 的壓縮資料重新壓縮後位元組可能不同，比對其他區塊
        var back = Blocks(File.ReadAllBytes(path));
        foreach (var (name, data) in Blocks(original).Where(b => b.Key != "KKEx"))
            Assert.Equal(data.ToArray(), back[name].ToArray());
        Assert.Equal(PluginKeys(original, "KCOX"), PluginKeys(File.ReadAllBytes(path), "KCOX"));
    }

    [Fact]
    public void 沒有ABMX的卡換回原順序後位元組完全相同()
    {
        var original = Card();
        var path = _tmp.Write("a.png", original);
        OutfitReorder.ApplyToFile(path, [1, 2, 3, 4, 5, 6, 0]);
        OutfitReorder.ApplyToFile(path, [6, 0, 1, 2, 3, 4, 5]);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void 重排不會斷開硬連結()
    {
        var path = _tmp.Write("a.png", Card());
        var link = _tmp["b.png"];
        HardLink.Create(link, path);
        OutfitReorder.ApplyToFile(path, Swap14);
        Assert.Equal(4, CardOutfits.Read(link)[0].Parts[0].Id);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2, 3, 4, 5 })] // 少一套
    [InlineData(new[] { 0, 0, 2, 3, 4, 5, 6 })] // 重複
    [InlineData(new[] { 0, 1, 2, 3, 4, 5, 7 })] // 超出範圍
    public void 順序不正確時丟出例外(int[] order)
    {
        Assert.Throws<ArgumentException>(() => OutfitReorder.Apply(Card(), order));
    }

    [Fact]
    public void 順序沒變時不改內容()
    {
        var original = Card(PluginData());
        Assert.Same(original, OutfitReorder.Apply(original, [0, 1, 2, 3, 4, 5, 6]));
    }

    [Fact]
    public void 列出不認得而且有資料的外掛()
    {
        var ext = FakeCard.Ext(
            ("some.unknown.plugin", [("Data", FakeCard.Bin(Pack((ref MessagePackWriter w) =>
            {
                w.WriteArrayHeader(1);
                w.Write(5);
            })))]),
            // 只有版本號、空清單的不算有資料
            ("empty.plugin", [("Version", Pack((ref MessagePackWriter w) => w.Write(3))), ("Files", FakeCard.Bin(Pack((ref MessagePackWriter w) => w.WriteArrayHeader(0))))]),
            // 認得的外掛
            ("KCOX", [("Overlays", FakeCard.Bin(Pack((ref MessagePackWriter w) => w.WriteMapHeader(0))))]));
        Assert.Equal(["some.unknown.plugin"], OutfitReorder.UnknownPlugins(Card(ext)));
        Assert.Empty(OutfitReorder.UnknownPlugins(Card(PluginData())));
    }

    [Fact]
    public void 用主程式的卡片庫重排()
    {
        var lib = TestLibrary.Load(_tmp);
        var (card, _) = lib.Import(_tmp.Write(Path.Combine("download", "KK_1.png"), Card()));
        lib.ReorderOutfits(card, Swap14);
        Assert.Equal(4, CardOutfits.Read(card.Paths[0])[0].Parts[0].Id);
    }
}
