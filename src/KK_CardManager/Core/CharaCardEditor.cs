using System.Buffers;
using System.IO;
using System.Text;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>
/// 直接改寫角色卡檔案：修改姓名、KK 卡和 Koikatsu Sunshine 卡互相轉換。
/// 只替換需要改的位元組，再修正區塊表的位置和大小，其他資料原封不動。
/// </summary>
public static class CharaCardEditor
{
    /// <summary>KK 的 Parameter 版本；KK 讀到比這個新的版本會跳過整個 Parameter（姓名、個性等）。</summary>
    private const string KkParameterVersion = "0.0.5";

    /// <summary>Koikatsu Sunshine 的 Parameter 版本。</summary>
    private const string SunshineParameterVersion = "0.0.6";

    /// <summary>MessagePack 資料裡某個值所在的範圍。</summary>
    private readonly record struct Span(int Start, int End)
    {
        public bool IsEmpty => End == 0;
    }

    private sealed class Block
    {
        public required string Name;
        public long Pos;
        public long Size;
        public Span PosSpan;
        public Span SizeSpan;
        public string? Version;
        public Span VersionSpan;
    }

    private sealed class Layout
    {
        public int MarkerStart;     // 卡片標記字串（含長度前綴）
        public int MarkerEnd;
        public string Marker = "";

        public int HeaderLenPos;    // int32 header 長度
        public int HeaderStart;     // header（MessagePack）
        public int HeaderLen;
        public long TotalLen;
        public int DataStart;       // 各區塊資料的起點

        /// <summary>每個區塊的名稱、位置、大小、版本，以及這些值在 header 裡的範圍。</summary>
        public List<Block> Blocks = [];

        public int ParamStart;
        public int ParamLen;
        public Span LastSpan;
        public Span FirstSpan;
        public Span ParamVersionSpan;
        public string LastName = "";
        public string FirstName = "";
        public string? ParamVersion;

        public Block ParamBlock => Blocks.First(b => b.Name == "Parameter");
    }

    /// <summary>角色卡各區塊的資料（區塊名稱 → 內容）與卡片標記。</summary>
    internal static (string Marker, Dictionary<string, ReadOnlyMemory<byte>> Blocks) ReadBlocks(byte[] bytes)
    {
        var l = Parse(bytes);
        var blocks = new Dictionary<string, ReadOnlyMemory<byte>>();
        foreach (var b in l.Blocks)
            blocks[b.Name] = bytes.AsMemory(l.DataStart + (int)b.Pos, (int)b.Size);
        return (l.Marker, blocks);
    }

    /// <summary>
    /// 換掉某些區塊的內容，其他區塊原封不動；依原本的順序重新排列各區塊並更新區塊表的位置、大小和資料總長度。
    /// 資料總長度之後如果還有其他資料，照樣接在最後面。
    /// </summary>
    internal static byte[] ReplaceBlocks(byte[] original, IReadOnlyDictionary<string, byte[]> replacements)
    {
        var l = Parse(original);
        foreach (var name in replacements.Keys)
            if (l.Blocks.All(b => b.Name != name)) throw Bad($"找不到 {name} 區塊");

        var ordered = l.Blocks.OrderBy(b => b.Pos).ToList();
        var headerEdits = new List<(Span, byte[])>();
        using var data = new MemoryStream();
        foreach (var b in ordered)
        {
            var bytes = replacements.TryGetValue(b.Name, out var r) ? r : original.AsSpan(l.DataStart + (int)b.Pos, (int)b.Size).ToArray();
            if (data.Position != b.Pos) headerEdits.Add((b.PosSpan, PackLong(data.Position)));
            if (bytes.Length != b.Size) headerEdits.Add((b.SizeSpan, PackLong(bytes.Length)));
            data.Write(bytes);
        }
        var header = Splice(original.AsSpan(l.HeaderStart, l.HeaderLen).ToArray(), headerEdits);

        using var ms = new MemoryStream(original.Length + 1024);
        ms.Write(original, 0, l.HeaderLenPos);
        ms.Write(BitConverter.GetBytes(header.Length));
        ms.Write(header);
        ms.Write(BitConverter.GetBytes(data.Length));
        data.Position = 0;
        data.CopyTo(ms);
        long tail = l.DataStart + l.TotalLen;
        if (tail < original.Length) ms.Write(original, (int)tail, original.Length - (int)tail);
        return ms.ToArray();
    }

    /// <summary>直接覆寫卡片檔案（保留硬連結）；失敗時寫回原內容。</summary>
    internal static void OverwriteFile(string path, byte[] original, byte[] result) => Overwrite(path, original, result);

    public static (string Last, string First) Read(string path)
    {
        var l = Parse(File.ReadAllBytes(path));
        return (l.LastName, l.FirstName);
    }

    /// <summary>修改姓和名。</summary>
    public static void Write(string path, string lastName, string firstName)
    {
        var original = File.ReadAllBytes(path);
        var l = Parse(original);
        if (l.LastName == lastName && l.FirstName == firstName) return;

        var result = Rewrite(original, l, null,
            [(l.LastSpan, PackString(lastName)), (l.FirstSpan, PackString(firstName))], []);

        // 寫入前先確認新的內容讀得回來
        var check = Parse(result);
        if (check.LastName != lastName || check.FirstName != firstName)
            throw new InvalidOperationException("產生的卡片資料驗證失敗，未寫入");
        Overwrite(path, original, result);
    }

    /// <summary>
    /// KK 卡和 Koikatsu Sunshine 卡互相轉換：卡片標記【KoiKatuChara】⇄【KoiKatuCharaSun】，
    /// Parameter 的版本（區塊表和區塊裡各一處）0.0.5 ⇄ 0.0.6。其他資料（外觀、服裝、外掛資料）不變。
    /// 只轉剛好是這兩種組合的卡，並確認轉過去再轉回來會得到和原檔完全相同的檔案（雜湊相同）才寫入。
    /// </summary>
    public static void ConvertGame(string path, bool toSunshine)
    {
        var original = File.ReadAllBytes(path);
        var result = ConvertBytes(original, toSunshine);
        byte[] back;
        try
        {
            back = ConvertBytes(result, !toSunshine);
        }
        catch (Exception)
        {
            back = [];
        }
        if (!back.AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("轉換後無法還原成原本的檔案，未寫入");
        Overwrite(path, original, result);
    }

    private static byte[] ConvertBytes(byte[] original, bool toSunshine)
    {
        var (fromMarker, fromVersion, toMarker, toVersion) = toSunshine
            ? (CardReader.CharaMarker, KkParameterVersion, CardReader.SunshineMarker, SunshineParameterVersion)
            : (CardReader.SunshineMarker, SunshineParameterVersion, CardReader.CharaMarker, KkParameterVersion);
        var l = Parse(original);
        if (l.Marker != fromMarker)
            throw Bad(toSunshine ? $"不是一般的 KK 卡（{l.Marker}）" : "不是 Koikatsu Sunshine 的卡");
        var block = l.ParamBlock;
        if (l.ParamVersionSpan.IsEmpty || block.VersionSpan.IsEmpty) throw Bad("找不到 Parameter 的版本");
        if (l.ParamVersion != fromVersion || block.Version != fromVersion)
            throw Bad($"Parameter 版本是 {block.Version} / {l.ParamVersion}，不是 {fromVersion}");

        var result = Rewrite(original, l, toMarker,
            [(l.ParamVersionSpan, PackString(toVersion))], [(block.VersionSpan, PackString(toVersion))]);

        // 確認：標記和版本改好了、姓名沒變、其他區塊的資料一個位元組都沒動
        var check = Parse(result);
        bool ok = check.Marker == toMarker
                  && check.ParamVersion == toVersion && check.ParamBlock.Version == toVersion
                  && check.LastName == l.LastName && check.FirstName == l.FirstName
                  && l.Blocks.Where(b => b.Name != "Parameter").All(b =>
                      check.Blocks.FirstOrDefault(n => n.Name == b.Name) is { } nb && nb.Size == b.Size
                      && original.AsSpan(l.DataStart + (int)b.Pos, (int)b.Size)
                          .SequenceEqual(result.AsSpan(check.DataStart + (int)nb.Pos, (int)nb.Size)));
        if (!ok) throw new InvalidOperationException("產生的卡片資料驗證失敗，未寫入");
        return result;
    }

    /// <summary>
    /// 依修改內容組出新的檔案：可換掉卡片標記、改 Parameter 區塊裡的值和 header 裡的值；
    /// Parameter 大小變了會一併修正它的 size、排在它後面區塊的 pos，以及資料總長度。
    /// </summary>
    private static byte[] Rewrite(byte[] original, Layout l, string? newMarker,
        List<(Span, byte[])> paramEdits, List<(Span, byte[])> headerEdits)
    {
        var param = original.AsSpan(l.ParamStart, l.ParamLen).ToArray();
        var newParam = Splice(param, paramEdits);
        long delta = newParam.Length - param.Length;

        var edits = new List<(Span, byte[])>(headerEdits);
        if (delta != 0)
        {
            long paramPos = l.ParamStart - l.DataStart;
            foreach (var b in l.Blocks)
            {
                if (b.Name == "Parameter")
                    edits.Add((b.SizeSpan, PackLong(b.Size + delta)));
                else if (b.Pos > paramPos)
                    edits.Add((b.PosSpan, PackLong(b.Pos + delta)));
            }
        }
        var header = original.AsSpan(l.HeaderStart, l.HeaderLen).ToArray();
        var newHeader = Splice(header, edits);

        using var ms = new MemoryStream(original.Length + 256);
        if (newMarker == null)
        {
            ms.Write(original, 0, l.HeaderLenPos);
        }
        else
        {
            ms.Write(original, 0, l.MarkerStart);
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true)) bw.Write(newMarker);
            ms.Write(original, l.MarkerEnd, l.HeaderLenPos - l.MarkerEnd);
        }
        ms.Write(BitConverter.GetBytes(newHeader.Length));
        ms.Write(newHeader);
        ms.Write(BitConverter.GetBytes(l.TotalLen + delta));
        ms.Write(original, l.DataStart, l.ParamStart - l.DataStart);
        ms.Write(newParam);
        int after = l.ParamStart + l.ParamLen;
        ms.Write(original, after, original.Length - after);
        return ms.ToArray();
    }

    /// <summary>直接覆寫原檔（不能刪掉重建，否則其他硬連結會斷開）；失敗時寫回原內容。</summary>
    private static void Overwrite(string path, byte[] original, byte[] result)
    {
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
        l.MarkerStart = (int)ms.Position;
        l.Marker = br.ReadString();
        l.MarkerEnd = (int)ms.Position;
        if (!l.Marker.StartsWith("【KoiKatuChara", StringComparison.Ordinal))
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

        var p = l.Blocks.FirstOrDefault(b => b.Name == "Parameter") ?? throw Bad("找不到 Parameter 區塊");
        foreach (var b in l.Blocks)
            if (b.Pos < 0 || b.Size < 0 || l.DataStart + b.Pos + b.Size > bytes.Length) throw Bad($"{b.Name} 區塊位置不正確");
        if (p.Size <= 0) throw Bad("Parameter 區塊位置不正確");
        l.ParamStart = (int)(l.DataStart + p.Pos);
        l.ParamLen = (int)p.Size;

        var r = new MessagePackReader(bytes.AsMemory(l.ParamStart, l.ParamLen));
        int n = r.ReadMapHeader();
        bool hasLast = false, hasFirst = false;
        for (int i = 0; i < n; i++)
        {
            var key = r.ReadString();
            int start = (int)r.Consumed;
            switch (key)
            {
                case "lastname":
                    l.LastName = r.ReadString() ?? "";
                    l.LastSpan = new Span(start, (int)r.Consumed);
                    hasLast = true;
                    break;
                case "firstname":
                    l.FirstName = r.ReadString() ?? "";
                    l.FirstSpan = new Span(start, (int)r.Consumed);
                    hasFirst = true;
                    break;
                case "version":
                    l.ParamVersion = r.ReadString();
                    l.ParamVersionSpan = new Span(start, (int)r.Consumed);
                    break;
                default:
                    r.Skip();
                    break;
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
                var b = new Block { Name = "" };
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
                        case "version":
                            b.Version = r.ReadString();
                            b.VersionSpan = new Span(start, (int)r.Consumed);
                            break;
                        case "pos":
                            b.Pos = r.ReadInt64();
                            b.PosSpan = new Span(start, (int)r.Consumed);
                            break;
                        case "size":
                            b.Size = r.ReadInt64();
                            b.SizeSpan = new Span(start, (int)r.Consumed);
                            break;
                        default:
                            r.Skip();
                            break;
                    }
                }
                if (name == null || b.PosSpan.IsEmpty || b.SizeSpan.IsEmpty) throw Bad("區塊表格式不正確");
                b.Name = name;
                l.Blocks.Add(b);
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
