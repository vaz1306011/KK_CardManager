using System.Buffers;
using System.IO;
using System.Text;
using KK_CardManager.Core;
using MessagePack;

namespace KK_CardManager.Tests.TestUtil;

/// <summary>產生測試用的卡片檔案：PNG 圖片後面接著和遊戲相同格式的卡片資料。</summary>
public static class FakeCard
{
    /// <summary>1×1 的 PNG。</summary>
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    /// <summary>
    /// 角色卡：區塊依序是 Custom、（Coordinate）、Parameter、Status、（KKEx）（Parameter 夾在中間，改名時後面區塊的位置要跟著調整）。
    /// <paramref name="sunshine"/> 時是 Koikatsu Sunshine 的卡（標記和 Parameter 版本不同）。
    /// 有 <paramref name="coordinate"/> 或 <paramref name="ext"/> 時加上服裝、外掛資料區塊（見 <see cref="Coordinate"/>、<see cref="Ext"/>）；
    /// <paramref name="status"/> 取代預設的 Status 區塊內容。
    /// </summary>
    public static byte[] Chara(string lastName, string firstName, bool sunshine = false, string? paramVersion = null,
        byte[]? coordinate = null, byte[]? ext = null, byte[]? status = null)
    {
        var version = paramVersion ?? (sunshine ? "0.0.6" : "0.0.5");
        var custom = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var param = Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(4);
            w.Write("version");
            w.Write(version);
            w.Write("lastname");
            w.Write(lastName);
            w.Write("firstname");
            w.Write(firstName);
            w.Write("nickname");
            w.Write("nick");
        });
        status ??= Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray();

        var blocks = new List<(string Name, string Version, byte[] Data)> { ("Custom", "0.0.0", custom) };
        if (coordinate != null) blocks.Add(("Coordinate", "0.0.0", coordinate));
        blocks.Add(("Parameter", version, param));
        blocks.Add(("Status", "0.0.2", status));
        if (ext != null) blocks.Add(("KKEx", "3", ext));
        long pos = 0;
        var header = Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(1);
            w.Write("lstInfo");
            w.WriteArrayHeader(blocks.Count);
            foreach (var (name, ver, data) in blocks)
            {
                w.WriteMapHeader(4);
                w.Write("name");
                w.Write(name);
                w.Write("version");
                w.Write(ver);
                w.Write("pos");
                w.Write(pos);
                w.Write("size");
                w.Write((long)data.Length);
                pos += data.Length;
            }
        });

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8);
        bw.Write(Png);
        bw.Write(100); // productNo
        bw.Write(sunshine ? CardReader.SunshineMarker : CardReader.CharaMarker);
        bw.Write("0.0.0"); // 卡片版本
        bw.Write(Png.Length); // 臉部圖片
        bw.Write(Png);
        bw.Write(header.Length);
        bw.Write(header);
        bw.Write(pos); // 資料總長度
        foreach (var (_, _, data) in blocks) bw.Write(data);
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>場景卡：PNG 後面直接是版本字串。</summary>
    public static byte[] Scene()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8);
        bw.Write(Png);
        bw.Write("1.1.2.1");
        bw.Write(new byte[16]);
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Coordinate 區塊：每套服裝是 int32 長度 + ChaFileClothes（parts 的 id、subPartsId），
    /// 後面接一段這套服裝特有的位元組（代替飾品和妝容，用來確認整套有一起搬）。
    /// </summary>
    public static byte[] Coordinate(params int[][] partIds) => Pack((ref MessagePackWriter w) =>
    {
        w.WriteArrayHeader(partIds.Length);
        for (int i = 0; i < partIds.Length; i++) w.Write(Outfit(partIds[i], i));
    });

    /// <summary>一套服裝的資料，<paramref name="tag"/> 決定後面那段特有的位元組。</summary>
    public static byte[] Outfit(int[] partIds, int tag)
    {
        var clothes = Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(2);
            w.Write("parts");
            w.WriteArrayHeader(partIds.Length);
            foreach (var id in partIds)
            {
                w.WriteMapHeader(2);
                w.Write("id");
                w.Write(id);
                w.Write("colorInfo");
                w.WriteNil();
            }
            w.Write("subPartsId");
            w.WriteArrayHeader(3);
            for (int k = 0; k < 3; k++) w.Write(0);
        });
        var accessories = Enumerable.Range(0, 16).Select(k => (byte)(tag * 16 + k)).ToArray();
        return [.. BitConverter.GetBytes(clothes.Length), .. clothes, .. accessories];
    }

    /// <summary>Status 區塊：目前穿的服裝。</summary>
    public static byte[] Status(int coordinateType) => Pack((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(2);
        w.Write("clothesState");
        w.Write(new byte[] { 0, 0, 0 });
        w.Write("coordinateType");
        w.Write(coordinateType);
    });

    /// <summary>KKEx 區塊：外掛名稱 → [版本, 資料]，資料是「名稱 → 值」的 map，值已經是 MessagePack（用 <see cref="Pack"/> 產生）。</summary>
    public static byte[] Ext(params (string Plugin, (string Key, byte[] Value)[] Data)[] plugins) => Pack((ref MessagePackWriter w) =>
    {
        w.WriteMapHeader(plugins.Length);
        foreach (var (plugin, data) in plugins)
        {
            w.Write(plugin);
            w.WriteArrayHeader(2);
            w.Write(0);
            w.WriteMapHeader(data.Length);
            foreach (var (key, value) in data)
            {
                w.Write(key);
                w.WriteRaw(value);
            }
        }
    });

    /// <summary>把 MessagePack 包成 bin（外掛常把資料序列化後再存成 byte[]）。</summary>
    public static byte[] Bin(byte[] inner) => Pack((ref MessagePackWriter w) => w.Write(inner));

    public delegate void WriteFn(ref MessagePackWriter w);

    public static byte[] Pack(WriteFn write)
    {
        var buf = new ArrayBufferWriter<byte>();
        var w = new MessagePackWriter(buf);
        write(ref w);
        w.Flush();
        return buf.WrittenSpan.ToArray();
    }
}
