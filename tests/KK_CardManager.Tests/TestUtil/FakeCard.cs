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
    /// 角色卡：區塊依序是 Custom、Parameter、Status（Parameter 夾在中間，改名時後面區塊的位置要跟著調整）。
    /// <paramref name="sunshine"/> 時是 Koikatsu Sunshine 的卡（標記和 Parameter 版本不同）。
    /// </summary>
    public static byte[] Chara(string lastName, string firstName, bool sunshine = false, string? paramVersion = null)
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
        var status = Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray();

        (string Name, string Version, byte[] Data)[] blocks =
        [
            ("Custom", "0.0.0", custom),
            ("Parameter", version, param),
            ("Status", "0.0.2", status),
        ];
        long pos = 0;
        var header = Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(1);
            w.Write("lstInfo");
            w.WriteArrayHeader(blocks.Length);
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

    private delegate void WriteFn(ref MessagePackWriter w);

    private static byte[] Pack(WriteFn write)
    {
        var buf = new ArrayBufferWriter<byte>();
        var w = new MessagePackWriter(buf);
        write(ref w);
        w.Flush();
        return buf.WrittenSpan.ToArray();
    }
}
