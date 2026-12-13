using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KK_CardManager.Core;

/// <summary>快照裡的一個實體檔案：所有位置和檔案資訊。</summary>
public sealed class FileRecord
{
    public List<string> Paths { get; set; } = [];
    public long Size { get; set; }
    public DateTime WriteUtc { get; set; }
    public DateTime CreateUtc { get; set; }
    public bool ReadOnly { get; set; }
}

/// <summary>
/// 區塊資料夾裡所有卡片檔案的快照（只看檔案資訊，不讀卡片內容，很快）。
/// 程式記下最後一次看到的樣子，下次讀取時比對，就知道在程式外（遊戲裡、檔案總管）刪除、修改、新增了哪些卡。
/// </summary>
public sealed class LibrarySnapshot
{
    /// <summary>檔案識別碼的算法改了就加一，舊快照比對前要先轉換（<see cref="Matching"/>）。</summary>
    private const int CurrentVersion = 1;

    /// <summary>舊版存的快照沒有這個欄位，讀出來是 0。</summary>
    public int Version { get; set; }

    public DateTime TakenUtc { get; set; }

    /// <summary>檔案識別碼（磁碟序號:檔案索引）→ 檔案。</summary>
    public Dictionary<string, FileRecord> Files { get; set; } = [];

    public static LibrarySnapshot Take(string root)
    {
        var snap = new LibrarySnapshot { Version = CurrentVersion, TakenUtc = DateTime.UtcNow };
        if (!Directory.Exists(root)) return snap;
        // 讀不到的檔案（例如正在寫入）不在 Files 裡，下次再看
        var index = CardIndex.Scan(root);
        foreach (var f in index.Files)
        {
            var key = $"{f.Key.Volume:X8}:{f.Key.Index:X16}";
            if (snap.Files.TryGetValue(key, out var rec))
            {
                rec.Paths.Add(f.Path);
                continue;
            }
            snap.Files[key] = new FileRecord
            {
                Paths = [f.Path],
                Size = f.Size,
                WriteUtc = f.WriteUtc,
                CreateUtc = f.CreateUtc,
                ReadOnly = f.ReadOnly,
            };
        }
        index.Save();
        foreach (var rec in snap.Files.Values) rec.Paths.Sort(StringComparer.OrdinalIgnoreCase);
        return snap;
    }

    /// <summary>
    /// 把這份（現在的）快照換成和 <paramref name="old"/> 一樣的識別碼，才能互相比對。
    /// 版本 0 的識別碼讀錯欄位：磁碟序號一定是 0，檔案索引只有低 32 位元、放在高位。
    /// </summary>
    public LibrarySnapshot Matching(LibrarySnapshot old)
    {
        if (old.Version >= CurrentVersion) return this;
        var result = new LibrarySnapshot { Version = old.Version, TakenUtc = TakenUtc };
        foreach (var (key, rec) in Files)
        {
            var index = Convert.ToUInt64(key[(key.IndexOf(':') + 1)..], 16);
            var legacy = $"{0:X8}:{index << 32:X16}";
            // 只有低 32 位元相同的檔案，舊版當成同一個，這裡照樣合併
            if (result.Files.TryGetValue(legacy, out var merged))
                merged.Paths = [.. merged.Paths.Concat(rec.Paths).Order(StringComparer.OrdinalIgnoreCase)];
            else
                result.Files[legacy] = new FileRecord
                {
                    Paths = [.. rec.Paths],
                    Size = rec.Size,
                    WriteUtc = rec.WriteUtc,
                    CreateUtc = rec.CreateUtc,
                    ReadOnly = rec.ReadOnly,
                };
        }
        return result;
    }

    private static string FileFor(string dir, string root) =>
        Path.Combine(dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16] + ".json");

    public static LibrarySnapshot? Load(string dir, string root)
    {
        try
        {
            var file = FileFor(dir, root);
            return File.Exists(file) ? JsonSerializer.Deserialize<LibrarySnapshot>(File.ReadAllText(file)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Save(string dir, string root)
    {
        Directory.CreateDirectory(dir);
        var file = FileFor(dir, root);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this));
        File.Move(file + ".tmp", file, true);
    }

    private static bool Same(FileRecord a, FileRecord b) =>
        a.Size == b.Size && a.WriteUtc == b.WriteUtc
        && a.Paths.SequenceEqual(b.Paths, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 比對舊快照和現在的快照，列出有變化的卡。
    /// 同一個位置從一個檔案換成另一個檔案（例如其他程式先刪再寫）當成同一張卡被修改。
    /// 內容改了或被刪掉的卡，用 <paramref name="backups"/> 找改之前的內容。
    /// </summary>
    public static List<CardChange> Diff(LibrarySnapshot old, LibrarySnapshot now, GameBackups? backups, BlobStore blobs)
    {
        now = now.Matching(old);
        var changes = new List<CardChange>();
        var gone = old.Files.Where(f => !now.Files.ContainsKey(f.Key)).Select(f => f.Value).ToList();
        var added = now.Files.Where(f => !old.Files.ContainsKey(f.Key)).Select(f => f.Value).ToList();

        foreach (var (key, o) in old.Files)
        {
            if (!now.Files.TryGetValue(key, out var n) || Same(o, n)) continue;
            changes.Add(Change(o, n, contentChanged: o.Size != n.Size || o.WriteUtc != n.WriteUtc, old.TakenUtc, backups, blobs));
        }

        foreach (var o in gone)
        {
            // 換成新檔案的：找有相同位置的新檔案
            var n = added.FirstOrDefault(a => a.Paths.Intersect(o.Paths, StringComparer.OrdinalIgnoreCase).Any());
            if (n != null) added.Remove(n);
            changes.Add(Change(o, n, contentChanged: true, old.TakenUtc, backups, blobs));
        }

        foreach (var n in added) changes.Add(Change(null, n, contentChanged: true, old.TakenUtc, backups, blobs));
        return changes;
    }

    private static CardChange Change(FileRecord? o, FileRecord? n, bool contentChanged, DateTime since, GameBackups? backups, BlobStore blobs)
    {
        var name = Path.GetFileName((n ?? o)!.Paths[0]);
        CardState? before = o == null ? null : State(o);
        CardState? after = n == null ? null : State(n);
        if (before != null && contentChanged)
        {
            var backup = backups?.Take(o!.Paths, o.Size, since);
            if (backup != null)
            {
                before.Hash = blobs.Adopt(backup);
                before.Stored = true;
            }
            else
            {
                before.ContentLost = true;
            }
            // 改之後的內容在復原時才備份；先記下雜湊，復原前才能確認沒有再被改過
            if (after != null)
            {
                try { after.Hash = BlobStore.HashOf(after.Paths[0]); }
                catch (Exception) { }
            }
        }
        return new CardChange { Name = name, Before = before, After = after };
    }

    private static CardState State(FileRecord r) => new()
    {
        Paths = [.. r.Paths],
        Size = r.Size,
        WriteUtc = r.WriteUtc,
        CreateUtc = r.CreateUtc,
        ReadOnly = r.ReadOnly,
        UrlKnown = false,
    };

    /// <summary>把比對結果寫成一句話，例如「在程式外刪除 2 張、修改 1 張」。</summary>
    public static string Describe(IReadOnlyList<CardChange> changes)
    {
        int deleted = changes.Count(c => c.After == null);
        int created = changes.Count(c => c.Before == null);
        int modified = changes.Count(c => c is { Before: not null, After: not null } && (c.Before.Hash != null || c.Before.ContentLost));
        int moved = changes.Count - deleted - created - modified;
        var parts = new List<string>();
        if (deleted > 0) parts.Add($"刪除 {deleted} 張");
        if (modified > 0) parts.Add($"修改 {modified} 張");
        if (created > 0) parts.Add($"新增 {created} 張");
        if (moved > 0) parts.Add($"搬動 {moved} 張");
        var names = changes.Count == 1 ? $"「{changes[0].Name}」" : "";
        return $"在程式外{string.Join("、", parts)}{names}";
    }
}

/// <summary>
/// 遊戲外掛（KK_CardManager.Renderer 的 CardBackup）在遊戲覆寫或刪除卡片前留下的備份：
/// 每個備份是「時間-編號.png」和記著原本完整路徑的「時間-編號.txt」。
/// </summary>
public sealed class GameBackups(string dir)
{
    public string Dir { get; } = dir;

    private List<(string Png, string Path, DateTime Utc)> List()
    {
        var result = new List<(string, string, DateTime)>();
        if (!Directory.Exists(Dir)) return result;
        foreach (var txt in Directory.EnumerateFiles(Dir, "*.txt"))
        {
            try
            {
                var png = Path.ChangeExtension(txt, ".png");
                if (!File.Exists(png)) continue;
                var name = Path.GetFileNameWithoutExtension(txt);
                var ticks = long.Parse(name.Split('-')[0]);
                result.Add((png, File.ReadAllText(txt).Trim(), new DateTime(ticks, DateTimeKind.Utc)));
            }
            catch (Exception)
            {
                // 外掛還在寫或格式不對就略過
            }
        }
        return result;
    }

    /// <summary>
    /// 找 <paramref name="since"/> 之後第一個備份到這張卡（任一個位置、大小相同）的備份，
    /// 也就是改之前的內容；拿走那個備份（呼叫的人要搬走 png），回傳 png 路徑。
    /// </summary>
    public string? Take(IReadOnlyList<string> paths, long size, DateTime since)
    {
        var match = List()
            .Where(b => b.Utc >= since.AddSeconds(-2) && paths.Contains(Path.GetFullPath(b.Path), StringComparer.OrdinalIgnoreCase))
            .Where(b => new FileInfo(b.Png).Length == size)
            .OrderBy(b => b.Utc)
            .FirstOrDefault();
        if (match.Png == null) return null;
        try { File.Delete(Path.ChangeExtension(match.Png, ".txt")); }
        catch (Exception) { }
        return match.Png;
    }

    /// <summary>刪掉太舊的備份（沒有被比對到的，例如不在任何區塊裡的卡）。</summary>
    public void Cleanup(TimeSpan maxAge)
    {
        foreach (var (png, _, utc) in List())
        {
            if (DateTime.UtcNow - utc < maxAge) continue;
            try
            {
                File.Delete(png);
                File.Delete(Path.ChangeExtension(png, ".txt"));
            }
            catch (Exception) { }
        }
    }
}
