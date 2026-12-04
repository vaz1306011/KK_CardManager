using System.IO;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>服裝裡的一件衣服：放在哪個部位、遊戲清單的類別與編號，模組衣服另外有 GUID。</summary>
/// <param name="ModGuid">Sideloader 模組的 GUID；原版衣服為 null。模組衣服的 Id 是模組自己的編號。</param>
public sealed record OutfitPart(string SlotName, int Category, int Id, string? ModGuid);

/// <summary>角色卡裡的一套服裝。</summary>
/// <param name="SubParts">上衣是水手服或制服外套時的三個零件（依序 A、B、C），水手服和外套各一組，用哪組要看上衣的種類。</param>
public sealed record Outfit(int Index, string Name, IReadOnlyList<OutfitPart> Parts,
    IReadOnlyList<OutfitPart> SailorParts, IReadOnlyList<OutfitPart> JacketParts)
{
    /// <summary>名稱是遊戲固定的位置名稱（校服、泳裝…）；MoreOutfits 多出來的服裝是卡片自己取的名稱，會跟著服裝搬。</summary>
    public bool FixedName { get; init; }
}

/// <summary>讀角色卡 Coordinate 區塊裡每套服裝用到的衣服。</summary>
public static class CardOutfits
{
    /// <summary>KK 的服裝順序。</summary>
    private static readonly string[] KkNames = ["校服（校內）", "校服（放學）", "運動服", "泳裝", "社團", "便服", "過夜"];

    /// <summary>Koikatsu Sunshine 的服裝順序。</summary>
    private static readonly string[] SunshineNames = ["便服", "泳裝", "睡衣", "浴巾"];

    /// <summary>衣服部位：顯示名稱、遊戲清單的類別、Sideloader 記錄用的屬性名稱。</summary>
    private static readonly (string Name, int Category, string Property)[] Slots =
    [
        ("上衣", 105, "ClothesTop"),
        ("下身", 106, "ClothesBot"),
        ("內衣", 107, "ClothesBra"),
        ("內褲", 108, "ClothesShorts"),
        ("手套", 109, "ClothesGloves"),
        ("褲襪", 110, "ClothesPants"),
        ("襪子", 111, "ClothesSocks"),
        ("室內鞋", 112, "ClothesShoesInner"),
        ("室外鞋", 112, "ClothesShoesOuter"),
    ];

    private static readonly (string Name, int Category, string Property)[] SailorSlots =
    [
        ("水手服 A", 200, "ClothesSailorSubA"),
        ("水手服 B", 201, "ClothesSailorSubB"),
        ("水手服 C", 202, "ClothesSailorSubC"),
    ];

    private static readonly (string Name, int Category, string Property)[] JacketSlots =
    [
        ("外套 A", 210, "ClothesJacketSubA"),
        ("外套 B", 211, "ClothesJacketSubB"),
        ("外套 C", 212, "ClothesJacketSubC"),
    ];

    private const string ResolverKey = "com.bepis.sideloader.universalautoresolver";
    private const string MoreOutfitsKey = "com.deathweasel.bepinex.moreoutfits";

    /// <summary>讀出卡片的每套服裝；不是角色卡或格式不對時丟出例外。</summary>
    public static List<Outfit> Read(string path)
    {
        var (marker, blocks) = CharaCardEditor.ReadBlocks(File.ReadAllBytes(path));
        if (!blocks.TryGetValue("Coordinate", out var coordinate)) throw new InvalidDataException("卡片裡沒有服裝資料");
        var names = marker == CardReader.SunshineMarker ? SunshineNames : KkNames;

        var resolved = new Dictionary<string, (string Guid, int Slot)>(StringComparer.Ordinal);
        var extraNames = new Dictionary<int, string>();
        if (blocks.TryGetValue("KKEx", out var ext)) ReadExtended(ext, resolved, extraNames);

        var reader = new MessagePackReader(coordinate);
        int count = reader.ReadArrayHeader();
        var result = new List<Outfit>(count);
        for (int i = 0; i < count; i++)
        {
            var bytes = reader.ReadBytes() ?? throw new InvalidDataException("服裝資料格式不正確");
            var (ids, subIds) = ReadClothes(System.Buffers.BuffersExtensions.ToArray(bytes));
            string name = i < names.Length ? names[i]
                : extraNames.TryGetValue(i, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"額外服裝 {i - names.Length + 1}";

            OutfitPart Part((string Name, int Category, string Property) slot, int id) =>
                resolved.TryGetValue($"outfit{i}.ChaFileClothes.{slot.Property}", out var r) && r.Slot == id
                    ? new OutfitPart(slot.Name, slot.Category, id, r.Guid)
                    : new OutfitPart(slot.Name, slot.Category, id, null);

            var parts = Slots.Take(ids.Count).Select((s, k) => Part(s, ids[k])).ToList();
            var sailor = SailorSlots.Take(subIds.Count).Select((s, k) => Part(s, subIds[k])).ToList();
            var jacket = JacketSlots.Take(subIds.Count).Select((s, k) => Part(s, subIds[k])).ToList();
            result.Add(new Outfit(i, name, parts, sailor, jacket) { FixedName = i < names.Length });
        }
        return result;
    }

    /// <summary>一套服裝的資料：int32 長度 + ChaFileClothes（MessagePack），後面接飾品和妝容。</summary>
    private static (List<int> Ids, List<int> SubIds) ReadClothes(byte[] bytes)
    {
        if (bytes.Length < 4) throw new InvalidDataException("服裝資料格式不正確");
        int len = BitConverter.ToInt32(bytes, 0);
        if (len <= 0 || 4 + len > bytes.Length) throw new InvalidDataException("服裝資料格式不正確");

        var ids = new List<int>();
        var subIds = new List<int>();
        var reader = new MessagePackReader(bytes.AsMemory(4, len));
        int n = reader.ReadMapHeader();
        for (int i = 0; i < n; i++)
        {
            switch (reader.ReadString())
            {
                case "parts":
                    int parts = reader.ReadArrayHeader();
                    for (int p = 0; p < parts; p++)
                    {
                        int id = 0;
                        int m = reader.ReadMapHeader();
                        for (int k = 0; k < m; k++)
                        {
                            if (reader.ReadString() == "id") id = reader.ReadInt32();
                            else reader.Skip();
                        }
                        ids.Add(id);
                    }
                    break;
                case "subPartsId":
                    int subs = reader.ReadArrayHeader();
                    for (int s = 0; s < subs; s++) subIds.Add(reader.ReadInt32());
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        return (ids, subIds);
    }

    /// <summary>
    /// KKEx 是「外掛名稱 → [版本, 資料]」的 map。讀 Sideloader 記錄的模組衣服（屬性名稱 → GUID 和模組編號），
    /// 以及 MoreOutfits 替額外服裝取的名稱。讀不懂的部分直接略過。
    /// </summary>
    private static void ReadExtended(ReadOnlyMemory<byte> ext, Dictionary<string, (string, int)> resolved, Dictionary<int, string> extraNames)
    {
        try
        {
            var reader = new MessagePackReader(ext);
            int n = reader.ReadMapHeader();
            for (int i = 0; i < n; i++)
            {
                var key = reader.ReadString();
                if (key is not (ResolverKey or MoreOutfitsKey) || reader.TryReadNil())
                {
                    reader.Skip();
                    continue;
                }
                int arr = reader.ReadArrayHeader();
                for (int a = 0; a < arr; a++)
                {
                    if (a != 1 || reader.NextMessagePackType != MessagePackType.Map)
                    {
                        reader.Skip();
                        continue;
                    }
                    int m = reader.ReadMapHeader();
                    for (int k = 0; k < m; k++)
                    {
                        var dataKey = reader.ReadString();
                        if (key == ResolverKey && dataKey == "info") ReadResolveInfos(ref reader, resolved);
                        else if (key == MoreOutfitsKey && dataKey == "CoordinateNames") ReadOutfitNames(ref reader, extraNames);
                        else reader.Skip();
                    }
                }
            }
        }
        catch (Exception)
        {
            // 外掛資料讀不懂時當成沒有模組衣服
        }
    }

    private static void ReadResolveInfos(ref MessagePackReader reader, Dictionary<string, (string, int)> resolved)
    {
        if (reader.TryReadNil()) return;
        int count = reader.ReadArrayHeader();
        for (int i = 0; i < count; i++)
        {
            var bytes = reader.ReadBytes();
            if (bytes == null) continue;
            try
            {
                var r = new MessagePackReader(bytes.Value);
                string? guid = null, property = null;
                int slot = 0;
                int m = r.ReadMapHeader();
                for (int k = 0; k < m; k++)
                {
                    switch (r.ReadString())
                    {
                        case "ModID": guid = r.ReadString(); break;
                        case "Property": property = r.ReadString(); break;
                        case "Slot": slot = r.ReadInt32(); break;
                        default: r.Skip(); break;
                    }
                }
                if (!string.IsNullOrWhiteSpace(guid) && property != null)
                    resolved.TryAdd(property, (guid.Trim(), slot));
            }
            catch (Exception)
            {
                // 單筆讀不懂就略過
            }
        }
    }

    /// <summary>MoreOutfits 的 CoordinateNames 是包成 bin 的 map（服裝編號 → 名稱）。</summary>
    private static void ReadOutfitNames(ref MessagePackReader reader, Dictionary<int, string> names)
    {
        if (reader.NextMessagePackType != MessagePackType.Binary)
        {
            reader.Skip();
            return;
        }
        var bytes = reader.ReadBytes();
        if (bytes == null) return;
        var r = new MessagePackReader(bytes.Value);
        int m = r.ReadMapHeader();
        for (int k = 0; k < m; k++)
        {
            int index = r.ReadInt32();
            var name = r.TryReadNil() ? null : r.ReadString();
            if (name != null) names[index] = name;
        }
    }
}
