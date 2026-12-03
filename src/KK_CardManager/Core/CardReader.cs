using System.Buffers.Binary;
using System.IO;
using System.Text;
using MessagePack;
using MessagePack.Resolvers;

namespace KK_CardManager.Core;

public enum CardType
{
    Unknown,
    Chara,
    Coordinate,
    Scene,
}

/// <param name="IsSunshine">Koikatsu Sunshine 的角色卡（【KoiKatuCharaSun】），KK 遊戲讀不進來。</param>
public sealed record CardInfo(CardType Type, string? Name, bool IsSunshine = false);

/// <summary>
/// 讀取 KK 卡片：PNG 圖片後面接著遊戲資料，從 IEND 之後判斷卡片種類並讀出角色名。
/// </summary>
public static class CardReader
{
    public const string CharaMarker = "【KoiKatuChara】";
    public const string SunshineMarker = "【KoiKatuCharaSun】";

    public static CardInfo Read(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs, Encoding.UTF8);
            if (!SkipPng(br)) return new CardInfo(CardType.Unknown, null);
            if (fs.Position >= fs.Length) return new CardInfo(CardType.Unknown, null);

            long dataStart = fs.Position;

            // 角色卡與服裝卡：int productNo + 標記字串
            if (fs.Length - dataStart > 4)
            {
                br.ReadInt32();
                if (TryReadString(br, out var marker))
                {
                    if (marker.StartsWith("【KoiKatuChara", StringComparison.Ordinal))
                        return new CardInfo(CardType.Chara, TryReadCharaName(br), marker == SunshineMarker);
                    if (marker.StartsWith("【KoiKatuClothes", StringComparison.Ordinal))
                        return new CardInfo(CardType.Coordinate, null);
                }
            }

            // 場景卡：直接是一個版本字串
            fs.Position = dataStart;
            if (TryReadString(br, out var version) && Version.TryParse(version, out _))
                return new CardInfo(CardType.Scene, null);
        }
        catch (Exception)
        {
            // 讀不懂的檔案一律當成未知
        }
        return new CardInfo(CardType.Unknown, null);
    }

    internal static bool SkipPng(BinaryReader br)
    {
        var sig = br.ReadBytes(8);
        if (sig.Length != 8 || sig[0] != 0x89 || sig[1] != 'P' || sig[2] != 'N' || sig[3] != 'G')
            return false;

        var s = br.BaseStream;
        Span<byte> head = stackalloc byte[8];
        while (s.Position + 12 <= s.Length)
        {
            if (s.Read(head) != 8) return false;
            uint len = BinaryPrimitives.ReadUInt32BigEndian(head);
            bool isEnd = head[4] == 'I' && head[5] == 'E' && head[6] == 'N' && head[7] == 'D';
            s.Position += len + 4; // 資料 + CRC
            if (isEnd) return true;
        }
        return false;
    }

    /// <summary>讀 BinaryWriter.Write(string) 格式的字串，長度不合理時回傳 false。</summary>
    private static bool TryReadString(BinaryReader br, out string value)
    {
        value = "";
        var s = br.BaseStream;
        int len = 0, shift = 0;
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0 || shift > 28) return false;
            len |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        if (len <= 0 || len > 256 || s.Position + len > s.Length) return false;
        value = Encoding.UTF8.GetString(br.ReadBytes(len));
        return true;
    }

    private static string? TryReadCharaName(BinaryReader br)
    {
        try
        {
            br.ReadString(); // 卡片版本
            int faceLen = br.ReadInt32();
            if (faceLen > 0) br.BaseStream.Position += faceLen;

            int headerLen = br.ReadInt32();
            var header = br.ReadBytes(headerLen);
            br.ReadInt64(); // 資料總長度
            long dataStart = br.BaseStream.Position;

            var options = ContractlessStandardResolver.Options;
            if (MessagePackSerializer.Deserialize<object>(header, options) is not IDictionary<object, object> map
                || !map.TryGetValue("lstInfo", out var lst) || lst is not object[] infos)
                return null;

            foreach (var o in infos)
            {
                if (o is not IDictionary<object, object> info) continue;
                if (info.TryGetValue("name", out var n) && n as string == "Parameter")
                {
                    long pos = Convert.ToInt64(info["pos"]);
                    long size = Convert.ToInt64(info["size"]);
                    br.BaseStream.Position = dataStart + pos;
                    var data = br.ReadBytes((int)size);
                    if (MessagePackSerializer.Deserialize<object>(data, options) is not IDictionary<object, object> p)
                        return null;
                    string last = p.TryGetValue("lastname", out var l) ? l as string ?? "" : "";
                    string first = p.TryGetValue("firstname", out var f) ? f as string ?? "" : "";
                    var name = $"{last} {first}".Trim();
                    return name.Length > 0 ? name : null;
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }
}
