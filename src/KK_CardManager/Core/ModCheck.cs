using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>卡片用到的一個 Sideloader 模組物件。</summary>
public sealed record ModUsage(string Guid, string? Property);

/// <summary>
/// 讀卡片裡 Sideloader（UniversalAutoResolver）記錄的模組 GUID。
/// 這些記錄是 MessagePack 的 map（ResolveInfo / StudioResolveInfo），GUID 放在 "ModID" 鍵，
/// 以 bin 原樣存在角色卡、服裝卡的 KKEx 資料和場景卡裡，所以直接在 PNG 後面的資料裡找 "ModID" 鍵就能涵蓋所有卡片種類。
/// </summary>
public static class CardMods
{
    /// <summary>MessagePack 的 fixstr "ModID"。</summary>
    private static readonly byte[] ModIdKey = [0xA5, (byte)'M', (byte)'o', (byte)'d', (byte)'I', (byte)'D'];

    /// <summary>卡片用到的模組（同一個 GUID 只留一筆，Property 取第一個讀到的）。讀不到時傳回空清單。</summary>
    public static IReadOnlyList<ModUsage> Read(string path)
    {
        byte[] data;
        int start;
        try
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var br = new BinaryReader(fs))
            {
                if (!CardReader.SkipPng(br)) return [];
                start = (int)fs.Position;
            }
            data = File.ReadAllBytes(path);
        }
        catch (Exception)
        {
            return [];
        }

        var result = new Dictionary<string, ModUsage>(StringComparer.OrdinalIgnoreCase);
        var span = data.AsSpan();
        int pos = start;
        while (pos < data.Length)
        {
            int i = span[pos..].IndexOf(ModIdKey);
            if (i < 0) break;
            int keyPos = pos + i;
            pos = keyPos + ModIdKey.Length;
            if (TryReadEntry(data, keyPos) is { } usage && !result.ContainsKey(usage.Guid))
                result[usage.Guid] = usage;
        }
        return result.Values.ToList();
    }

    /// <summary>
    /// 從 "ModID" 鍵讀出 GUID；鍵前面若是 map 開頭（ModID 是第一個欄位），整個 map 讀一遍順便拿 Property。
    /// </summary>
    private static ModUsage? TryReadEntry(byte[] data, int keyPos)
    {
        if (keyPos > 0 && data[keyPos - 1] is >= 0x80 and <= 0x8F)
        {
            try
            {
                var reader = new MessagePackReader(data.AsMemory(keyPos - 1));
                int count = reader.ReadMapHeader();
                string? guid = null, property = null;
                for (int k = 0; k < count; k++)
                {
                    var key = reader.ReadString();
                    if (key == "ModID") guid = reader.ReadString();
                    else if (key == "Property") property = reader.ReadString();
                    else reader.Skip();
                }
                if (!string.IsNullOrWhiteSpace(guid)) return new ModUsage(guid.Trim(), property);
            }
            catch (Exception)
            {
                // 不是完整的 map，改成只讀 GUID
            }
        }

        try
        {
            var reader = new MessagePackReader(data.AsMemory(keyPos + ModIdKey.Length));
            if (reader.NextMessagePackType != MessagePackType.String) return null;
            var guid = reader.ReadString();
            return string.IsNullOrWhiteSpace(guid) ? null : new ModUsage(guid.Trim(), null);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>已安裝的模組（manifest.xml 的內容與檔案位置）。</summary>
public sealed record InstalledMod(string Guid, string? Name, string? Version, string? Author, string Path);

/// <summary>
/// 遊戲 mods 資料夾裡已安裝的模組（.zipmod / .zip 裡的 manifest.xml）。
/// 讀過的檔案依路徑、大小、修改時間快取起來，第二次掃描只需要列檔案。
/// </summary>
public static class ModIndex
{
    private sealed class CacheEntry
    {
        /// <summary>快取格式版本，舊版快取沒有名稱等欄位，要重讀。</summary>
        public int Schema { get; set; }
        public long Size { get; set; }
        public long Modified { get; set; }
        public string? Guid { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Author { get; set; }
    }

    private const int CacheSchema = 1;

    private static string CachePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KK_CardManager", "mods-cache.json");

    public static string ModsFolder(string gameRoot) => System.IO.Path.Combine(gameRoot, "mods");

    /// <summary>
    /// 掃描遊戲的 mods 資料夾，傳回已安裝的模組（GUID 不分大小寫；同一個 GUID 有多個檔案時取路徑排序第一個）。
    /// 資料夾不存在時丟出 DirectoryNotFoundException。
    /// </summary>
    public static Dictionary<string, InstalledMod> Scan(string gameRoot, IProgress<string>? progress = null)
    {
        var folder = ModsFolder(gameRoot);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"找不到模組資料夾：{folder}");

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".zipmod", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var cache = LoadCache();
        var newCache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        var lockObj = new object();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            CacheEntry entry;
            try
            {
                var fi = new FileInfo(file);
                long modified = fi.LastWriteTimeUtc.Ticks;
                if (cache.TryGetValue(file, out var c) && c.Schema == CacheSchema && c.Size == fi.Length && c.Modified == modified)
                    entry = c;
                else
                    entry = ReadManifest(file, fi.Length, modified);
            }
            catch (Exception)
            {
                return;
            }
            lock (lockObj)
            {
                newCache[file] = entry;
                if (++done % 200 == 0) progress?.Report($"掃描模組中…（{done} / {files.Count}）");
            }
        });

        SaveCache(newCache);

        var mods = new Dictionary<string, InstalledMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, e) in newCache.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(e.Guid) || mods.ContainsKey(e.Guid)) continue;
            mods[e.Guid] = new InstalledMod(e.Guid, e.Name, e.Version, e.Author, path);
        }
        return mods;
    }

    /// <summary>讀 zip 裡的 manifest.xml；優先用根目錄那份。</summary>
    private static CacheEntry ReadManifest(string file, long size, long modified)
    {
        var entry = new CacheEntry { Schema = CacheSchema, Size = size, Modified = modified };
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var manifest = zip.Entries.FirstOrDefault(e => e.FullName.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase))
                           ?? zip.Entries.FirstOrDefault(e => e.Name.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase));
            if (manifest == null) return entry;
            using var s = manifest.Open();
            // StreamReader 會依 BOM 判斷 UTF-8 / UTF-16
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var xml = reader.ReadToEnd();
            // 有些 manifest 的 XML 格式不完全正確，直接抓標籤比解析整份 XML 可靠
            entry.Guid = Tag(xml, "guid");
            entry.Name = Tag(xml, "name");
            entry.Version = Tag(xml, "version");
            entry.Author = Tag(xml, "author");
        }
        catch (Exception)
        {
        }
        return entry;
    }

    /// <summary>manifest 根層級的標籤內容（第一個符合的）；沒有或空白時傳回 null。</summary>
    private static string? Tag(string xml, string name)
    {
        var m = Regex.Match(xml, $@"<{name}>\s*(.*?)\s*</{name}>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        var v = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        return v.Length > 0 ? v : null;
    }

    private static Dictionary<string, CacheEntry> LoadCache()
    {
        try
        {
            if (File.Exists(CachePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(CachePath));
                if (d != null) return new Dictionary<string, CacheEntry>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception)
        {
        }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveCache(Dictionary<string, CacheEntry> cache)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath)!);
            var temp = CachePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(cache));
            File.Move(temp, CachePath, overwrite: true);
        }
        catch (Exception)
        {
            // 快取寫不進去只會讓下次掃描慢一點
        }
    }
}

/// <summary>卡片用到的一個模組：有沒有安裝，以及用到它的卡片。</summary>
public sealed class UsedMod(string guid, InstalledMod? installed)
{
    public string Guid { get; } = guid;

    /// <summary>已安裝的模組；缺少時為 null。</summary>
    public InstalledMod? Installed { get; } = installed;

    public bool IsMissing => Installed == null;
    public string StatusText => IsMissing ? "缺少" : "已安裝";
    public string? Name => Installed?.Name;
    public string? Version => Installed?.Version;
    public string? FileName => Installed == null ? null : System.IO.Path.GetFileName(Installed.Path);

    public List<Card> Cards { get; } = [];
    public SortedSet<string> Properties { get; } = new(StringComparer.Ordinal);

    public int CardCount => Cards.Count;
    public string CardNames => string.Join("、", Cards.Select(c => c.DisplayName));
    public string PropertyText => string.Join("、", Properties);
}

public static class ModChecker
{
    /// <summary>
    /// 比對卡片用到的模組和已安裝的模組，傳回所有用到的模組：缺少的在前，同狀態裡用到的卡多的在前。
    /// </summary>
    public static List<UsedMod> Check(IEnumerable<(Card Card, IReadOnlyList<ModUsage> Mods)> cards,
        IReadOnlyDictionary<string, InstalledMod> installed)
    {
        var used = new Dictionary<string, UsedMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (card, mods) in cards)
        foreach (var m in mods)
        {
            if (!used.TryGetValue(m.Guid, out var um))
                used[m.Guid] = um = new UsedMod(m.Guid, installed.GetValueOrDefault(m.Guid));
            if (!um.Cards.Contains(card)) um.Cards.Add(card);
            if (m.Property != null) um.Properties.Add(m.Property);
        }
        return used.Values
            .OrderByDescending(m => m.IsMissing)
            .ThenByDescending(m => m.CardCount)
            .ThenBy(m => m.Guid, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>
/// 每張卡用到的模組 GUID 快取（依檔案路徑、大小、修改時間），清單的「模組」欄用；
/// 找 GUID 要讀完整張卡，大量卡片時第二次以後只需要比對檔案資訊。
/// </summary>
public static class CardModCache
{
    private sealed class Entry
    {
        public long Size { get; set; }
        public long Modified { get; set; }
        public List<string> Guids { get; set; } = [];
    }

    private static string CachePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KK_CardManager", "card-mods-cache.json");

    private static readonly object Lock = new();
    private static Dictionary<string, Entry>? _cache;
    private static bool _dirty;

    /// <summary>卡片用到的模組 GUID；檔案沒變就用快取，否則重讀卡片。</summary>
    public static IReadOnlyList<string> Get(string path)
    {
        long size, modified;
        try
        {
            var fi = new FileInfo(path);
            (size, modified) = (fi.Length, fi.LastWriteTimeUtc.Ticks);
        }
        catch (Exception)
        {
            return [];
        }
        lock (Lock)
        {
            _cache ??= Load();
            if (_cache.TryGetValue(path, out var e) && e.Size == size && e.Modified == modified) return e.Guids;
        }
        var guids = CardMods.Read(path).Select(m => m.Guid).ToList();
        lock (Lock)
        {
            _cache[path] = new Entry { Size = size, Modified = modified, Guids = guids };
            _dirty = true;
        }
        return guids;
    }

    /// <summary>有新讀的卡才寫回檔案。</summary>
    public static void Save()
    {
        string json;
        lock (Lock)
        {
            if (!_dirty || _cache == null) return;
            json = JsonSerializer.Serialize(_cache);
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath)!);
            var temp = CachePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, CachePath, overwrite: true);
        }
        catch (Exception)
        {
            // 快取寫不進去只會讓下次檢查慢一點
        }
    }

    private static Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(CachePath)
                && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(CachePath)) is { } d)
                return new Dictionary<string, Entry>(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
        }
        return new(StringComparer.OrdinalIgnoreCase);
    }
}
