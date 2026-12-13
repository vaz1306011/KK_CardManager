using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KK_CardManager.Core;

/// <summary>卡片裡和網址資料流裡讀出來的東西。</summary>
/// <param name="Name">角色名，只有角色卡讀。</param>
/// <param name="StoredUrl">存在檔案上的網址，見 <see cref="SiteUrl.Read"/>。</param>
public readonly record struct CardDetails(string? Name, bool IsSunshine, string? StoredUrl);

/// <summary>掃描到的一個位置；同一張卡的每個位置除了路徑以外都一樣。</summary>
public readonly record struct IndexedFile(string Path, FileKey Key, ulong FileId, long Size, DateTime WriteUtc,
    DateTime CreateUtc, bool ReadOnly);

/// <summary>
/// 一個區塊資料夾的掃描結果，存在硬碟上，下次掃描（包含下次開程式）只打開和上次不一樣的卡。
/// 哪些卡沒變看資料夾清單就知道（<see cref="DirectoryScan"/>）：一張卡的每個位置都和上次一樣才算沒變。
/// 這份資料只是快取，刪掉或讀寫失敗都只是下次掃描比較慢。
/// </summary>
public sealed class CardIndex
{
    /// <summary>存的內容或讀卡片的方式改了就加一，舊的快取整份不用。</summary>
    private const int Version = 1;

    private sealed class Stamp
    {
        public ulong Index { get; set; }
        public long Size { get; set; }
        public long Write { get; set; }
        public long Change { get; set; }
    }

    private sealed class Record
    {
        public long Size { get; set; }
        public DateTime WriteUtc { get; set; }
        public DateTime CreateUtc { get; set; }
        public bool ReadOnly { get; set; }

        /// <summary>下面三項讀過了沒有（比對快照的掃描用不到，不讀）。</summary>
        public bool Detailed { get; set; }

        /// <summary>讀的時候是不是當成角色卡（只有角色卡讀角色名）；和這次不同時重新讀。</summary>
        public bool Chara { get; set; }

        public string? Name { get; set; }
        public bool Sunshine { get; set; }
        public string? Url { get; set; }
    }

    private sealed class Data
    {
        public int Version { get; set; }
        public Dictionary<string, Stamp> Files { get; set; } = [];
        public Dictionary<ulong, Record> Cards { get; set; } = [];
    }

    private static readonly object FileLock = new();

    private readonly string _cacheFile;
    private readonly Data _data;
    private bool _dirty;

    public List<IndexedFile> Files { get; } = [];

    /// <summary>有變動但打不開的檔案。</summary>
    public List<(string Path, string Error)> Failures { get; } = [];

    /// <summary>這次掃描打開的卡（和上次不一樣的）有幾張。</summary>
    public int Opened { get; private set; }

    private CardIndex(string cacheFile, Data data)
    {
        _cacheFile = cacheFile;
        _data = data;
    }

    internal static string CacheFileFor(string root) => Path.Combine(AppPaths.LocalData, "scan-cache",
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16] + ".json");

    public static CardIndex Scan(string root)
    {
        var cacheFile = CacheFileFor(root);
        var entries = DirectoryScan.Png(root);
        var old = Load(cacheFile) is { Version: Version } d ? d : new Data();
        var index = new CardIndex(cacheFile, new Data { Version = Version });
        // 清單不跟進 junction，所有檔案都和區塊資料夾在同一個磁碟
        index.Read(entries, old, HardLink.GetVolume(root));
        return index;
    }

    private void Read(List<DirectoryEntry> entries, Data old, uint volume)
    {
        // 有任何一個位置是新的、改過的、不見的，那張卡就要重新讀
        var changed = new HashSet<ulong>();
        var gone = new HashSet<string>(old.Files.Keys, StringComparer.Ordinal);
        foreach (var e in entries)
        {
            _data.Files[e.Path] = new Stamp { Index = e.Index, Size = e.Size, Write = e.Write, Change = e.Change };
            gone.Remove(e.Path);
            if (!old.Files.TryGetValue(e.Path, out var s))
                changed.Add(e.Index);
            else if (s.Index != e.Index || s.Size != e.Size || s.Write != e.Write || s.Change != e.Change)
            {
                changed.Add(e.Index);
                changed.Add(s.Index);
            }
        }
        foreach (var path in gone) changed.Add(old.Files[path].Index);
        if (changed.Count > 0 || gone.Count > 0) _dirty = true;

        var failed = new HashSet<ulong>();
        foreach (var e in entries)
        {
            if (failed.Contains(e.Index)) continue;
            if (!_data.Cards.TryGetValue(e.Index, out var record))
            {
                if (changed.Contains(e.Index) || !old.Cards.TryGetValue(e.Index, out record))
                {
                    try
                    {
                        record = Open(e.Path);
                        Opened++;
                        _dirty = true;
                    }
                    catch (Exception ex)
                    {
                        // 不記下來，下次再試
                        failed.Add(e.Index);
                        Failures.Add((e.Path, ex.Message));
                        _data.Files.Remove(e.Path);
                        continue;
                    }
                }
                _data.Cards[e.Index] = record;
            }
            Files.Add(new IndexedFile(e.Path, HardLink.KeyOfFileId(volume, e.Index), e.Index, record.Size,
                record.WriteUtc, record.CreateUtc, record.ReadOnly));
        }
    }

    /// <summary>打開檔案讀目前的大小和時間（資料夾清單裡的可能是舊的）。</summary>
    private static Record Open(string path)
    {
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new Record
        {
            Size = RandomAccess.GetLength(h),
            WriteUtc = File.GetLastWriteTimeUtc(h),
            CreateUtc = File.GetCreationTimeUtc(h),
            ReadOnly = (File.GetAttributes(h) & FileAttributes.ReadOnly) != 0,
        };
    }

    /// <summary>卡片的內容和網址，卡片沒變時直接用上次讀到的。</summary>
    public CardDetails Details(IndexedFile file, bool chara)
    {
        var record = _data.Cards[file.FileId];
        if (record.Detailed && record.Chara == chara) return new CardDetails(record.Name, record.Sunshine, record.Url);

        // 正在被別的程式寫入時讀到的不能記下來
        bool readable = CanRead(file.Path);
        var details = ReadDetails(file.Path, chara);
        if (readable)
        {
            (record.Detailed, record.Chara, record.Name, record.Sunshine, record.Url) =
                (true, chara, details.Name, details.IsSunshine, details.StoredUrl);
            _dirty = true;
        }
        return details;
    }

    /// <summary>直接讀卡片，不經過快取。</summary>
    public static CardDetails ReadDetails(string path, bool chara)
    {
        var info = chara ? CardReader.Read(path) : null;
        return new CardDetails(chara ? info!.Name ?? "" : null, info?.IsSunshine ?? false, SiteUrl.Read(path));
    }

    private static bool CanRead(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Data? Load(string file)
    {
        try
        {
            lock (FileLock)
                return File.Exists(file) ? JsonSerializer.Deserialize<Data>(File.ReadAllBytes(file)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>有變化才寫回硬碟。</summary>
    public void Save()
    {
        if (!_dirty) return;
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(_data);
            lock (FileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cacheFile)!);
                File.WriteAllBytes(_cacheFile + ".tmp", json);
                File.Move(_cacheFile + ".tmp", _cacheFile, true);
            }
            _dirty = false;
        }
        catch (Exception)
        {
        }
    }
}
