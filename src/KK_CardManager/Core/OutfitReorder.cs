using System.IO;
using System.Text.RegularExpressions;
using MessagePack;
using MessagePack.Resolvers;

namespace KK_CardManager.Core;

/// <summary>
/// 重新排列角色卡的服裝順序（例如校服和泳裝對調）。
/// 每套服裝本身（衣服、20 個基本飾品、妝容，以及存在服裝裡的外掛資料）整套搬；
/// 外掛存在角色身上、用服裝編號對應的資料也跟著改編號，像 MoreAccessories 的額外飾品、MaterialEditor、KCOX 等。
/// 不認得的外掛如果可能有依服裝存的資料，會列在 <see cref="UnknownPlugins"/>，由使用者決定要不要繼續。
/// </summary>
public static class OutfitReorder
{
    /// <summary>確定沒有依服裝存資料的外掛。</summary>
    private static readonly HashSet<string> NoOutfitData =
    [
        "marco.authordata", "KK_PregnancyPlus", "KK_Pregnancy", "Marco.SkinEffects", "orange.spork.advikplugin",
        "com.deathweasel.bepinex.uncensorselector", "org.njaecha.plugins.editfangs", "KK_InvisibleBody",
        "com.deathweasel.bepinex.eyecontrol", "Sauceke.SexFaces", "MigrationHelper", "com.snw.bepinex.breastphysicscontroller",
        "KK_Profile", "LewdCrestX", "picolet21.koikatsu.LewdCrest", "com.deathweasel.bepinex.colliders",
        "com.deathweasel.bepinex.studiocolliders", "Bulge", "PluginListTool", "CreamAssWipe", "BetterPenetrationController",
        "com.deathweasel.bepinex.animationcontroller", "com.deathweasel.bepinex.eyeshaking", "Keitaro.UncensorDetails",
        "kkpe", "KK_FutaMod", "BonerStateSync.Global",
    ];

    /// <summary>外掛資料裡以服裝編號為鍵的 map。</summary>
    private static readonly Dictionary<string, string[]> OutfitKeyedMaps = new()
    {
        ["com.deathweasel.bepinex.hairaccessorycustomizer"] = ["HairAccessories"],
        ["KCOX"] = ["Overlays"],
        ["com.deathweasel.bepinex.pushup"] = ["Pushup_BraData", "Pushup_TopData"],
        ["com.deathweasel.bepinex.clothingunlocker"] = ["ClothingUnlocked"],
        ["Accessory_States"] = ["CoordinateData"],
        ["Additional_Card_Info"] = ["CoordinateInfo"],
        ["com.deathweasel.bepinex.moreoutfits"] = ["CoordinateNames"],
        [CharaOverlays] = ["AllCharaOverlayTable"],
        ["KSOX"] = ["Lookup"],
        ["MaskRemover"] = ["MaskToggles"],
        ["madevil.kk.PPCAM"] = ["BodyMaskList"],
        ["AAAAAAAAAAAA_Data"] = ["accParents"],
        ["org.njaecha.plugins.anal"] = ["Graphs", "GraphData"],
        ["BonerStateSync"] = ["EnableStiletto"],
    };

    /// <summary>外掛資料裡的清單，每一筆用某個欄位記服裝編號。</summary>
    private static readonly Dictionary<string, (string[] Lists, string Field)> OutfitFieldLists = new()
    {
        ["nakay.kk.ClothingBlendShape"] = (["ClothesDataSet"], "Coordinate"),
        ["madevil.kk.ass"] = (["TriggerPropertyList", "TriggerGroupList"], "Coordinate"),
        ["com.deathweasel.bepinex.dynamicboneeditor"] = (["AccessoryDynamicBoneData"], "CoordinateIndex"),
        ["madevil.kk.wtf"] = (["WhateverTheFuckRules"], "Coordinate"),
        ["BonerStateSync"] = (["BonerPropertyList"], "Coordinate"),
        ["BendUrAcc"] = (["BendModifierList"], "Coordinate"),
    };

    private const string Resolver = "com.bepis.sideloader.universalautoresolver";
    private const string MoreAccessories = "moreAccessories";
    private const string MaterialEditor = "com.deathweasel.bepinex.materialeditor";
    private const string ObjImport = "org.njaecha.plugins.objimport";
    private const string Dbde = "org.njaecha.plugins.dbde";
    private const string AlphaMask = "nakay.kk.ChaAlphaMask";
    private const string CharaAccessory = "madevil.kk.ca";
    private const string Abmx = "KKABMPlugin.ABMData";
    private const string CharaOverlays = "com.jim60105.kk.charaoverlaysbasedoncoordinate";

    private static readonly MessagePackSerializerOptions Lz4Options =
        MessagePackSerializerOptions.Standard.WithResolver(ContractlessStandardResolver.Instance)
            .WithCompression(MessagePackCompression.Lz4Block);

    private static readonly MessagePackSerializerOptions PlainOptions =
        MessagePackSerializerOptions.Standard.WithResolver(ContractlessStandardResolver.Instance);

    /// <summary>
    /// 卡片裡不認得、可能有依服裝存資料的外掛（GUID）。這些外掛的資料不會跟著搬，
    /// 換完之後它們的效果可能會套到別套服裝上。
    /// </summary>
    public static List<string> UnknownPlugins(byte[] card)
    {
        var (_, blocks) = CharaCardEditor.ReadBlocks(card);
        var result = new List<string>();
        if (!blocks.TryGetValue("KKEx", out var ext)) return result;
        if (MsgPackNode.Parse(ext) is not MsgPackMap root) return result;
        foreach (var entry in root.Entries)
        {
            var key = entry.Key.AsString();
            if (key == null || IsKnown(key) || IsEmpty(key, entry.Value)) continue;
            result.Add(key);
        }
        return result;
    }

    private static bool IsKnown(string key) =>
        NoOutfitData.Contains(key) || OutfitKeyedMaps.ContainsKey(key) || OutfitFieldLists.ContainsKey(key)
        || key is Resolver or MoreAccessories or MaterialEditor or ObjImport or Dbde or AlphaMask or CharaAccessory or Abmx;

    /// <summary>沒有內容（nil、空的資料、或只有空清單）的外掛資料可以不管。</summary>
    private static bool IsEmpty(string key, MsgPackNode value)
    {
        if (value is not MsgPackArray { Items.Count: >= 2 } arr || arr.Items[1] is not MsgPackMap data) return true;
        foreach (var e in data.Entries)
        {
            var node = e.Value;
            if (node.AsBinary() is { } bin)
            {
                try
                {
                    node = MsgPackNode.Parse(bin);
                }
                catch (Exception)
                {
                    return false;
                }
            }
            bool empty = node switch
            {
                MsgPackMap m => m.Entries.Count == 0,
                MsgPackArray a => a.Items.All(i => i is MsgPackArray { Items.Count: 0 } || i is MsgPackRaw r && r.Bytes.Span[0] == 0xC0),
                MsgPackRaw r => r.AsBinary() == null && r.AsString() is not { Length: > 64 }, // 版本號這類設定值不算資料
                _ => false,
            };
            if (!empty) return false;
        }
        return true;
    }

    /// <summary>
    /// 依新順序改寫卡片檔案。order[新位置] = 原本的服裝編號。
    /// 寫入前確認：服裝資料照新順序排好、其他區塊沒動，而且用相反的順序再排一次會變回原本的檔案。
    /// </summary>
    public static void ApplyToFile(string path, IReadOnlyList<int> order)
    {
        var original = File.ReadAllBytes(path);
        var result = Apply(original, order);
        var inverse = new int[order.Count];
        for (int i = 0; i < order.Count; i++) inverse[order[i]] = i;
        byte[] back;
        try
        {
            back = Apply(result, inverse);
        }
        catch (Exception)
        {
            back = [];
        }
        if (!Normalize(back).AsSpan().SequenceEqual(Normalize(original)))
            throw new InvalidOperationException("換回原本的順序後和原檔不同，未寫入");
        CharaCardEditor.OverwriteFile(path, original, result);
    }

    public static byte[] Apply(byte[] original, IReadOnlyList<int> order)
    {
        var (_, blocks) = CharaCardEditor.ReadBlocks(original);
        if (!blocks.TryGetValue("Coordinate", out var coordinateBlock)) throw new InvalidDataException("卡片裡沒有服裝資料");

        var coordinates = ReadCoordinates(coordinateBlock);
        int count = coordinates.Count;
        if (order.Count != count || order.Distinct().Count() != count || order.Any(i => i < 0 || i >= count))
            throw new ArgumentException("服裝順序不正確", nameof(order));
        if (order.Select((o, i) => o == i).All(x => x)) return original;

        // 原本第 old 套 → 新的位置
        var map = new int[count];
        for (int i = 0; i < count; i++) map[order[i]] = i;
        int Remap(int index) => index >= 0 && index < count ? map[index] : index;

        var replacements = new Dictionary<string, byte[]>
        {
            ["Coordinate"] = WriteCoordinates(order.Select(i => coordinates[i]).ToList()),
        };
        if (blocks.TryGetValue("Status", out var status)) replacements["Status"] = RemapStatus(status, Remap);
        if (blocks.TryGetValue("KKEx", out var ext)) replacements["KKEx"] = RemapExtended(ext, Remap, order, count);

        var result = CharaCardEditor.ReplaceBlocks(original, replacements);

        // 確認：服裝照新順序、沒改的區塊一個位元組都沒動
        var (_, check) = CharaCardEditor.ReadBlocks(result);
        var newCoordinates = ReadCoordinates(check["Coordinate"]);
        bool ok = newCoordinates.Count == count
                  && Enumerable.Range(0, count).All(i => newCoordinates[i].Span.SequenceEqual(coordinates[order[i]].Span))
                  && blocks.Keys.All(check.ContainsKey)
                  && blocks.Where(b => !replacements.ContainsKey(b.Key)).All(b => b.Value.Span.SequenceEqual(check[b.Key].Span));
        if (!ok) throw new InvalidOperationException("產生的卡片資料驗證失敗，未寫入");
        return result;
    }

    private static List<ReadOnlyMemory<byte>> ReadCoordinates(ReadOnlyMemory<byte> block)
    {
        var reader = new MessagePackReader(block);
        int n = reader.ReadArrayHeader();
        var list = new List<ReadOnlyMemory<byte>>(n);
        for (int i = 0; i < n; i++)
            list.Add(System.Buffers.BuffersExtensions.ToArray(reader.ReadBytes() ?? throw new InvalidDataException("服裝資料格式不正確")));
        return list;
    }

    private static byte[] WriteCoordinates(List<ReadOnlyMemory<byte>> list)
    {
        var array = new MsgPackArray();
        foreach (var c in list) array.Items.Add(MsgPackNode.Binary(c.ToArray()));
        return array.ToBytes();
    }

    /// <summary>Status 區塊的 coordinateType 是目前穿的那套，跟著換到新位置。</summary>
    private static byte[] RemapStatus(ReadOnlyMemory<byte> status, Func<int, int> remap)
    {
        if (MsgPackNode.Parse(status) is not MsgPackMap map) return status.ToArray();
        if (map["coordinateType"] is { } type) map["coordinateType"] = type.MapInt(remap);
        return map.ToBytes();
    }

    private static byte[] RemapExtended(ReadOnlyMemory<byte> ext, Func<int, int> remap, IReadOnlyList<int> order, int count)
    {
        if (MsgPackNode.Parse(ext) is not MsgPackMap root) return ext.ToArray();
        foreach (var entry in root.Entries)
        {
            var key = entry.Key.AsString();
            if (key == null || entry.Value is not MsgPackArray { Items.Count: >= 2 } arr || arr.Items[1] is not MsgPackMap data) continue;

            if (OutfitKeyedMaps.TryGetValue(key, out var maps))
                foreach (var name in maps)
                    EditValue(data, name, node => RemapKeys(node, remap, key == "org.njaecha.plugins.anal" ? "Outfit" : null));

            if (OutfitFieldLists.TryGetValue(key, out var lists))
                foreach (var name in lists.Lists)
                    EditValue(data, name, node => RemapField(node, lists.Field, remap, null));

            switch (key)
            {
                case CharaOverlays:
                    // 每套服裝一筆的陣列
                    EditValue(data, "IrisDisplaySideList", node => PermuteArray(node, order, count));
                    break;
                case Resolver:
                    if (data["info"] is MsgPackArray infos)
                        for (int i = 0; i < infos.Items.Count; i++)
                            infos.Items[i] = EditBinary(infos.Items[i], node => RemapResolveInfo(node, remap));
                    break;
                case MoreAccessories:
                    if (data["additionalAccessories"]?.AsString() is { } xml)
                        data["additionalAccessories"] = MsgPackNode.String(RemapAccessoryXml(xml, remap));
                    break;
                case MaterialEditor:
                    foreach (var e in data.Entries)
                        if (e.Key.AsString() is { } listName && listName.EndsWith("List"))
                            e.Value = EditBinary(e.Value, node => RemapField(node, "CoordinateIndex", remap,
                                item => item["ObjectType"]?.AsInt() is 1 or 2)); // 衣服、飾品
                    break;
                case ObjImport:
                    RemapSuffixKeys(data, @"^(slots|meshes)(\d+)$", remap);
                    break;
                case Dbde:
                    RemapSuffixKeys(data, @"^(AccessoryEdits|NormalEdits)(\d+)$", remap);
                    break;
                case AlphaMask:
                    EditValue(data, "SyncClothesKind", node => PermuteRows(node, order));
                    break;
                case CharaAccessory:
                    if (data["ReferralIndex"]?.AsInt() is { } referral and >= 0)
                        data["ReferralIndex"] = data["ReferralIndex"]!.MapInt(remap);
                    break;
                case Abmx:
                    EditValue(data, "boneData", node => node, raw => RemapAbmx(raw, order, count));
                    break;
            }
        }
        return root.ToBytes();
    }

    /// <summary>
    /// 改外掛資料裡的某個值：值是 bin 的話（外掛多半把資料再包一層 MessagePack）解開改完再包回去，
    /// 否則直接改。rawEdit 用在需要自己處理整段 bin 的情況。
    /// </summary>
    private static void EditValue(MsgPackMap data, string name, Func<MsgPackNode, MsgPackNode> edit, Func<byte[], byte[]>? rawEdit = null)
    {
        var entry = data.Entries.FirstOrDefault(e => e.Key.AsString() == name);
        if (entry == null) return;
        if (rawEdit != null)
        {
            if (entry.Value.AsBinary() is { } bin) entry.Value = MsgPackNode.Binary(rawEdit(bin.ToArray()));
            return;
        }
        entry.Value = EditBinary(entry.Value, edit);
    }

    private static MsgPackNode EditBinary(MsgPackNode node, Func<MsgPackNode, MsgPackNode> edit)
    {
        if (node.AsBinary() is { } bin) return MsgPackNode.Binary(edit(MsgPackNode.Parse(bin)).ToBytes());
        return edit(node);
    }

    /// <summary>以服裝編號為鍵的 map 換鍵；innerField 不是 null 時，值裡面同名的欄位也一起改。</summary>
    private static MsgPackNode RemapKeys(MsgPackNode node, Func<int, int> remap, string? innerField)
    {
        if (node is not MsgPackMap map) return node;
        foreach (var e in map.Entries)
        {
            e.Key = e.Key.MapInt(remap);
            if (innerField != null && e.Value is MsgPackMap inner && inner[innerField]?.AsInt() is { } v)
                inner[innerField] = inner[innerField]!.MapInt(remap);
        }
        return map;
    }

    /// <summary>每套服裝一筆的陣列照新順序排。</summary>
    private static MsgPackNode PermuteArray(MsgPackNode node, IReadOnlyList<int> order, int count)
    {
        if (node is not MsgPackArray list || list.Items.Count < count) return node;
        var old = list.Items.ToList();
        for (int i = 0; i < count; i++) list.Items[i] = old[order[i]];
        return list;
    }

    /// <summary>
    /// 二維陣列 [服裝, …]，MessagePack 存成 [列數, 欄數, [攤平的值]]。照新順序搬整列；
    /// 原本沒有那一列（服裝數比陣列列數多）的位置填 -1（沒有設定）。
    /// </summary>
    private static MsgPackNode PermuteRows(MsgPackNode node, IReadOnlyList<int> order)
    {
        if (node is not MsgPackArray { Items.Count: 3 } a || a.Items[0].AsInt() is not { } rows || a.Items[1].AsInt() is not { } cols
            || a.Items[2] is not MsgPackArray flat || flat.Items.Count != rows * cols) return node;
        var old = flat.Items.ToList();
        for (int i = 0; i < Math.Min(rows, order.Count); i++)
            for (int j = 0; j < cols; j++)
                flat.Items[i * cols + j] = order[i] < rows ? old[order[i] * cols + j] : MsgPackNode.Int(-1);
        return a;
    }

    /// <summary>清單裡每一筆的服裝編號欄位；filter 不是 null 時只改符合的項目。</summary>
    private static MsgPackNode RemapField(MsgPackNode node, string field, Func<int, int> remap, Func<MsgPackMap, bool>? filter)
    {
        if (node is not MsgPackArray list) return node;
        foreach (var item in list.Items)
        {
            if (item is not MsgPackMap m || filter?.Invoke(m) == false) continue;
            if (m[field]?.AsInt() is { } v) m[field] = m[field]!.MapInt(remap);
        }
        return list;
    }

    private static readonly Regex OutfitProperty = new(@"^outfit(\d+)\.", RegexOptions.CultureInvariant);

    /// <summary>Sideloader 的模組記錄：服裝和飾品的屬性名稱是「outfit編號.…」。</summary>
    private static MsgPackNode RemapResolveInfo(MsgPackNode node, Func<int, int> remap)
    {
        if (node is not MsgPackMap m || m["Property"]?.AsString() is not { } property) return node;
        var match = OutfitProperty.Match(property);
        if (!match.Success) return node;
        int index = int.Parse(match.Groups[1].Value);
        m["Property"] = MsgPackNode.String($"outfit{remap(index)}." + property[match.Length..]);
        return m;
    }

    private static readonly Regex AccessorySet = new(@"(<accessorySet\b[^>]*?\btype="")(\d+)("")", RegexOptions.CultureInvariant);

    /// <summary>MoreAccessories 的額外飾品是 XML，每套服裝一個 accessorySet，type 是服裝編號。</summary>
    private static string RemapAccessoryXml(string xml, Func<int, int> remap) =>
        AccessorySet.Replace(xml, m => m.Groups[1].Value + remap(int.Parse(m.Groups[2].Value)) + m.Groups[3].Value);

    /// <summary>每套服裝一組、鍵名結尾是服裝編號的資料（ObjImport 的 slots0、DBDE 的 AccessoryEdits0 等）。</summary>
    private static void RemapSuffixKeys(MsgPackMap data, string pattern, Func<int, int> remap)
    {
        foreach (var e in data.Entries)
        {
            if (e.Key.AsString() is not { } name) continue;
            var m = Regex.Match(name, pattern);
            if (m.Success) e.Key = MsgPackNode.String(m.Groups[1].Value + remap(int.Parse(m.Groups[2].Value)));
        }
    }

    /// <summary>
    /// ABMX 每根骨頭有一個依服裝的調整陣列；只有一筆時所有服裝共用，不用動，
    /// 有多筆時照新順序重排。資料通常用 LZ4 壓縮過。
    /// </summary>
    private static byte[] RemapAbmx(byte[] bin, IReadOnlyList<int> order, int count)
    {
        bool compressed = IsLz4(bin);
        if (MessagePackSerializer.Deserialize<object>(bin, Lz4Options) is not object[] bones) return bin;
        if (!PadAbmx(bones, count)) return bin;
        foreach (var bone in bones)
        {
            if (bone is not object[] { Length: >= 2 } b || b[1] is not object[] { Length: > 1 } modifiers) continue;
            var result = (object[])modifiers.Clone();
            for (int i = 0; i < count; i++) result[i] = modifiers[order[i]];
            b[1] = result;
        }
        return MessagePackSerializer.Serialize<object>(bones, compressed ? Lz4Options : PlainOptions);
    }

    /// <summary>
    /// 依服裝的調整陣列比服裝數少時，補到和服裝數一樣長。ABMX 讀到沒有資料的服裝就是不調整，
    /// 等同空的調整值（縮放 1、長度 1、位移 0、旋轉 0），補上之後換位置也不會改變效果。
    /// 傳回是否有依服裝的陣列。
    /// </summary>
    private static bool PadAbmx(object[] bones, int count)
    {
        bool any = false;
        foreach (var bone in bones)
        {
            if (bone is not object[] { Length: >= 2 } b || b[1] is not object[] { Length: > 1 } modifiers) continue;
            any = true;
            if (modifiers.Length >= count) continue;
            b[1] = modifiers.Concat(Enumerable.Range(0, count - modifiers.Length).Select(_ => EmptyModifier())).ToArray();
        }
        return any;
    }

    private static object EmptyModifier() => new object[] { new[] { 1f, 1f, 1f }, 1f, new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f } };

    /// <summary>MessagePack-CSharp 的 LZ4 壓縮格式是 ext 99。</summary>
    private static bool IsLz4(byte[] bin)
    {
        var r = new MessagePackReader(bin);
        if (r.NextMessagePackType != MessagePackType.Extension) return false;
        return r.ReadExtensionFormatHeader().TypeCode == 99;
    }

    /// <summary>比對用：把 ABMX 的壓縮資料解開並補齊長度，壓縮結果或補齊的部分不同但效果相同時視為相同。</summary>
    private static byte[] Normalize(byte[] card)
    {
        if (card.Length == 0) return card;
        var (_, blocks) = CharaCardEditor.ReadBlocks(card);
        if (!blocks.TryGetValue("KKEx", out var ext) || MsgPackNode.Parse(ext) is not MsgPackMap root) return card;
        var abmx = root.Entries.FirstOrDefault(e => e.Key.AsString() == Abmx);
        if (abmx?.Value is not MsgPackArray { Items.Count: >= 2 } arr || arr.Items[1] is not MsgPackMap data) return card;
        int count = ReadCoordinates(blocks["Coordinate"]).Count;
        EditValue(data, "boneData", n => n, raw =>
        {
            var bones = MessagePackSerializer.Deserialize<object>(raw, Lz4Options);
            if (bones is object[] list) PadAbmx(list, count);
            return MessagePackSerializer.Serialize(bones, PlainOptions);
        });
        return CharaCardEditor.ReplaceBlocks(card, new Dictionary<string, byte[]> { ["KKEx"] = root.ToBytes() });
    }
}
