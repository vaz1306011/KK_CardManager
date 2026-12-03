using System.Buffers;
using System.IO;
using System.Text;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>
/// 讀寫角色卡的姓（lastname）和名（firstname）。
/// 只替換 Parameter 區塊裡這兩個字串的位元組，再修正區塊表的位置和大小，其他資料原封不動。
/// </summary>
public static class CharaNameEditor
{
    /// <summary>MessagePack 資料裡某個值所在的範圍。</summary>
    private readonly record struct Span(int Start, int End);

    private sealed class Layout
    {
        public int HeaderLenPos;    // int32 header 長度
        public int HeaderStart;     // header（MessagePack）
        public int HeaderLen;
        public long TotalLen;
        public int DataStart;       // 各區塊資料的起點

        /// <summary>每個區塊的名稱、位置、大小，以及 pos / size 在 header 裡的範圍。</summary>
        public List<(string Name, long Pos, long Size, Span PosSpan, Span SizeSpan)> Blocks = [];

        public int ParamStart;
        public int ParamLen;
        public Span LastSpan;
        public Span FirstSpan;
        public string LastName = "";
        public string FirstName = "";
    }

    public static (string Last, string First) Read(string path)
    {
        var l = Parse(File.ReadAllBytes(path));
        return (l.LastName, l.FirstName);
    }

    public static void Write(string path, string lastName, string firstName)
    {
        var original = File.ReadAllBytes(path);
        var l = Parse(original);
        if (l.LastName == lastName && l.FirstName == firstName) return;

        // Parameter 區塊：替換姓名字串
        var param = original.AsSpan(l.ParamStart, l.ParamLen).ToArray();
        var newParam = Splice(param, [(l.LastSpan, PackString(lastName)), (l.FirstSpan, PackString(firstName))]);
        long delta = newParam.Length - param.Length;

        // header：Parameter 的 size 變了，排在它後面的區塊 pos 要跟著移
        long paramPos = l.ParamStart - l.DataStart;
        var headerEdits = new List<(Span, byte[])>();
        foreach (var b in l.Blocks)
        {
            if (b.Name == "Parameter")
                headerEdits.Add((b.SizeSpan, PackLong(b.Size + delta)));
            else if (b.Pos > paramPos)
                headerEdits.Add((b.PosSpan, PackLong(b.Pos + delta)));
        }
        var header = original.AsSpan(l.HeaderStart, l.HeaderLen).ToArray();
        var newHeader = Splice(header, headerEdits);

        using var ms = new MemoryStream(original.Length + 256);
        ms.Write(original, 0, l.HeaderLenPos);
        ms.Write(BitConverter.GetBytes(newHeader.Length));
        ms.Write(newHeader);
        ms.Write(BitConverter.GetBytes(l.TotalLen + delta));
        ms.Write(original, l.DataStart, l.ParamStart - l.DataStart);
        ms.Write(newParam);
        int after = l.ParamStart + l.ParamLen;
        ms.Write(original, after, original.Length - after);
        var result = ms.ToArray();

        // 寫入前先確認新的內容讀得回來
        var check = Parse(result);
        if (check.LastName != lastName || check.FirstName != firstName)
            throw new InvalidOperationException("產生的卡片資料驗證失敗，未寫入");

        // 直接覆寫原檔（不能刪掉重建，否則其他硬連結會斷開）；失敗時寫回原內容
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        try
        {
            fs.Write(result);
            fs.SetLength(result.Length);
            fs.Flush(true);
        }
        catch
        {
            try
            {
                fs.Position = 0;
                fs.Write(original);
                fs.SetLength(original.Length);
            }
            catch (Exception) { }
            throw;
        }
    }

    private static Layout Parse(byte[] bytes)
    {
        var l = new Layout();
        using var ms = new MemoryStream(bytes, false);
        using var br = new BinaryReader(ms, Encoding.UTF8);

        if (!CardReader.SkipPng(br)) throw Bad("不是 PNG 檔案");
        br.ReadInt32(); // productNo
        if (!br.ReadString().StartsWith("【KoiKatuChara", StringComparison.Ordinal))
            throw Bad("不是角色卡");
        br.ReadString(); // 卡片版本
        int faceLen = br.ReadInt32();
        if (faceLen > 0) ms.Position += faceLen;

        l.HeaderLenPos = (int)ms.Position;
        l.HeaderLen = br.ReadInt32();
        l.HeaderStart = (int)ms.Position;
        if (l.HeaderLen <= 0 || l.HeaderStart + l.HeaderLen > bytes.Length) throw Bad("區塊表長度不正確");
        ms.Position += l.HeaderLen;
        l.TotalLen = br.ReadInt64();
        l.DataStart = (int)ms.Position;

        ParseHeader(l, bytes.AsMemory(l.HeaderStart, l.HeaderLen));

        var p = l.Blocks.FirstOrDefault(b => b.Name == "Parameter");
        if (p.Name == null) throw Bad("找不到 Parameter 區塊");
        if (p.Pos < 0 || p.Size <= 0 || l.DataStart + p.Pos + p.Size > bytes.Length) throw Bad("Parameter 區塊位置不正確");
        l.ParamStart = (int)(l.DataStart + p.Pos);
        l.ParamLen = (int)p.Size;

        var r = new MessagePackReader(bytes.AsMemory(l.ParamStart, l.ParamLen));
        int n = r.ReadMapHeader();
        bool hasLast = false, hasFirst = false;
        for (int i = 0; i < n; i++)
        {
            var key = r.ReadString();
            int start = (int)r.Consumed;
            if (key == "lastname")
            {
                l.LastName = r.ReadString() ?? "";
                l.LastSpan = new Span(start, (int)r.Consumed);
                hasLast = true;
            }
            else if (key == "firstname")
            {
                l.FirstName = r.ReadString() ?? "";
                l.FirstSpan = new Span(start, (int)r.Consumed);
                hasFirst = true;
            }
            else
            {
                r.Skip();
            }
        }
        if (!hasLast || !hasFirst) throw Bad("Parameter 裡找不到姓名欄位");
        return l;
    }

    private static void ParseHeader(Layout l, ReadOnlyMemory<byte> header)
    {
        var r = new MessagePackReader(header);
        int n = r.ReadMapHeader();
        for (int i = 0; i < n; i++)
        {
            if (r.ReadString() != "lstInfo")
            {
                r.Skip();
                continue;
            }
            int count = r.ReadArrayHeader();
            for (int j = 0; j < count; j++)
            {
                string? name = null;
                long pos = 0, size = 0;
                Span posSpan = default, sizeSpan = default;
                int m = r.ReadMapHeader();
                for (int k = 0; k < m; k++)
                {
                    var key = r.ReadString();
                    int start = (int)r.Consumed;
                    switch (key)
                    {
                        case "name":
                            name = r.ReadString();
                            break;
                        case "pos":
                            pos = r.ReadInt64();
                            posSpan = new Span(start, (int)r.Consumed);
                            break;
                        case "size":
                            size = r.ReadInt64();
                            sizeSpan = new Span(start, (int)r.Consumed);
                            break;
                        default:
                            r.Skip();
                            break;
                    }
                }
                if (name == null || posSpan.End == 0 || sizeSpan.End == 0) throw Bad("區塊表格式不正確");
                l.Blocks.Add((name, pos, size, posSpan, sizeSpan));
            }
        }
    }

    private static InvalidDataException Bad(string msg) => new($"無法讀取角色卡：{msg}");

    /// <summary>依序替換多個範圍（範圍不重疊）。</summary>
    private static byte[] Splice(byte[] src, List<(Span Span, byte[] New)> edits)
    {
        using var ms = new MemoryStream(src.Length + 64);
        int at = 0;
        foreach (var (span, value) in edits.OrderBy(e => e.Span.Start))
        {
            ms.Write(src, at, span.Start - at);
            ms.Write(value);
            at = span.End;
        }
        ms.Write(src, at, src.Length - at);
        return ms.ToArray();
    }

    private static byte[] PackString(string s)
    {
        var buf = new ArrayBufferWriter<byte>();
        var w = new MessagePackWriter(buf);
        w.Write(s);
        w.Flush();
        return buf.WrittenSpan.ToArray();
    }

    private static byte[] PackLong(long v)
    {
        var buf = new ArrayBufferWriter<byte>();
        var w = new MessagePackWriter(buf);
        w.Write(v);
        w.Flush();
        return buf.WrittenSpan.ToArray();
    }
}
