using System.IO;
using System.Security.Cryptography;

namespace KK_CardManager.Core;

/// <summary>
/// 一張卡（一個實體檔案）在某個時間點的狀態：所有位置（硬連結）、檔案資訊、網址，
/// 需要時還有內容的雜湊和備份。復原時把卡片改回這個狀態。
/// </summary>
public sealed class CardState
{
    /// <summary>卡片所有位置的完整路徑。</summary>
    public List<string> Paths { get; set; } = [];

    public long Size { get; set; }
    public DateTime WriteUtc { get; set; }

    /// <summary>建立時間就是匯入時間，清單會依它排序，復原內容時一起改回。</summary>
    public DateTime CreateUtc { get; set; }

    public bool ReadOnly { get; set; }

    /// <summary>存在替代資料流的網址（null 是沒有存過）；<see cref="UrlKnown"/> 為 false 時不知道、不還原。</summary>
    public string? Url { get; set; }

    public bool UrlKnown { get; set; } = true;

    /// <summary>內容的雜湊；null 代表這個動作不改內容，復原時不用比對和還原內容。</summary>
    public string? Hash { get; set; }

    /// <summary>內容已經備份在 <see cref="BlobStore"/>（以 <see cref="Hash"/> 命名）。</summary>
    public bool Stored { get; set; }

    /// <summary>內容變了但沒有備份（例如在遊戲裡改的時候外掛沒有裝），無法還原內容。</summary>
    public bool ContentLost { get; set; }

    /// <summary>
    /// 讀出卡片目前的狀態；<paramref name="paths"/> 裡已經不存在的位置略過，全部不存在時回傳 null。
    /// <paramref name="store"/> 不是 null 時順便備份內容，<paramref name="hash"/> 為 true 時算內容雜湊。
    /// </summary>
    public static CardState? Capture(IEnumerable<string> paths, bool hash = false, BlobStore? store = null)
    {
        var existing = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count == 0) return null;
        var fi = new FileInfo(existing[0]);
        var state = new CardState
        {
            Paths = existing,
            Size = fi.Length,
            WriteUtc = fi.LastWriteTimeUtc,
            CreateUtc = fi.CreationTimeUtc,
            ReadOnly = fi.IsReadOnly,
            Url = SiteUrl.Read(existing[0]),
        };
        if (store != null)
        {
            state.Hash = store.Put(existing[0]);
            state.Stored = true;
        }
        else if (hash)
        {
            state.Hash = BlobStore.HashOf(existing[0]);
        }
        return state;
    }

    /// <summary>
    /// 卡片現在是不是還是這個狀態：每個位置都在、都是同一個檔案，內容（或大小和修改時間）也一樣。
    /// 不一樣代表之後又被改過，復原前要先問。
    /// </summary>
    public bool Matches()
    {
        if (Paths.Count == 0 || !Paths.All(File.Exists)) return false;
        try
        {
            var key = HardLink.GetKey(Paths[0]);
            if (Paths.Skip(1).Any(p => HardLink.GetKey(p) != key)) return false;
            var fi = new FileInfo(Paths[0]);
            if (Hash != null) return fi.Length == Size && BlobStore.HashOf(Paths[0]) == Hash;
            return fi.Length == Size && fi.LastWriteTimeUtc == WriteUtc;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>資料夾（項目資料夾、最愛項目的 junction）在某個時間點的狀態。</summary>
public sealed class DirState
{
    public string Path { get; set; } = "";
    public bool Exists { get; set; }

    /// <summary>junction 指向的資料夾；一般資料夾為 null。</summary>
    public string? Target { get; set; }

    public string? Url { get; set; }

    public bool SameAs(DirState o) =>
        Exists == o.Exists && (!Exists || (string.Equals(Target, o.Target, StringComparison.OrdinalIgnoreCase) && Url == o.Url));

    /// <summary>讀出 <paramref name="root"/> 和底下所有資料夾的狀態（不進 junction 裡面）。</summary>
    public static void CaptureTree(string root, Dictionary<string, DirState> into)
    {
        var di = new DirectoryInfo(root);
        if (!di.Exists) return;
        var state = new DirState { Path = di.FullName, Exists = true, Url = SiteUrl.Read(di.FullName) };
        if (di.LinkTarget != null)
        {
            try { state.Target = HardLink.GetFinalPath(di.FullName); }
            catch (Exception) { state.Target = di.LinkTarget; }
            into[state.Path] = state;
            return;
        }
        into[state.Path] = state;
        IEnumerable<DirectoryInfo> subs;
        try { subs = di.EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }).ToList(); }
        catch (Exception) { return; }
        foreach (var sub in subs) CaptureTree(sub.FullName, into);
    }
}

/// <summary>
/// 卡片內容的備份：檔名是內容的雜湊，相同內容只存一份。
/// 用複製的方式保留替代資料流（網址），還原時也用複製，網址會跟著回來。
/// </summary>
public sealed class BlobStore(string dir)
{
    public string Dir { get; } = dir;

    public string PathOf(string hash) => System.IO.Path.Combine(Dir, hash + ".png");

    public bool Has(string hash) => File.Exists(PathOf(hash));

    public static string HashOf(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>備份檔案內容，回傳雜湊。</summary>
    public string Put(string file)
    {
        var hash = HashOf(file);
        var target = PathOf(hash);
        if (File.Exists(target)) return hash;
        Directory.CreateDirectory(Dir);
        var temp = target + ".tmp";
        File.Copy(file, temp, true);
        File.SetAttributes(temp, FileAttributes.Normal);
        File.Move(temp, target, true);
        return hash;
    }

    /// <summary>把檔案搬進來當備份（例如遊戲外掛留下的備份），回傳雜湊。</summary>
    public string Adopt(string file)
    {
        var hash = HashOf(file);
        var target = PathOf(hash);
        Directory.CreateDirectory(Dir);
        if (File.Exists(target)) File.Delete(file);
        else File.Move(file, target);
        return hash;
    }

    /// <summary>刪掉沒有用到的備份。</summary>
    public void Collect(IReadOnlySet<string> used)
    {
        if (!Directory.Exists(Dir)) return;
        foreach (var f in Directory.EnumerateFiles(Dir))
        {
            var name = System.IO.Path.GetFileName(f);
            var hash = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name[..^4] : null;
            if (hash != null && used.Contains(hash)) continue;
            try { File.Delete(f); }
            catch (Exception) { }
        }
    }

    public long TotalSize() => !Directory.Exists(Dir) ? 0
        : new DirectoryInfo(Dir).EnumerateFiles().Sum(f => f.Length);
}
