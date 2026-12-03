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
public static partial class CardMods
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

/// <summary>
/// 遊戲 mods 資料夾裡已安裝的模組（.zipmod / .zip 裡 manifest.xml 的 guid）。
/// 讀過的檔案依路徑、大小、修改時間快取起來，第二次掃描只需要列檔案。
/// </summary>
public static partial class ModIndex
{
    private sealed class CacheEntry
    {
        public long Size { get; set; }
        public long Modified { get; set; }
        public string? Guid { get; set; }
    }

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KK_CardManager", "mods-cache.json");

    public static string ModsFolder(string gameRoot) => Path.Combine(gameRoot, "mods");

    /// <summary>掃描遊戲的 mods 資料夾，傳回已安裝模組的 GUID（不分大小寫）。資料夾不存在時丟出 DirectoryNotFoundException。</summary>
    public static HashSet<string> Scan(string gameRoot, IProgress<string>? progress = null)
    {
        var folder = ModsFolder(gameRoot);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"找不到模組資料夾：{folder}");

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".zipmod", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var cache = LoadCache();
        var newCache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        var lockObj = new object();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            CacheEntry entry;
            try
            {
                var fi = new FileInfo(file);
                long modified = fi.LastWriteTimeUtc.Ticks;
                if (cache.TryGetValue(file, out var c) && c.Size == fi.Length && c.Modified == modified)
                    entry = c;
                else
                    entry = new CacheEntry { Size = fi.Length, Modified = modified, Guid = ReadGuid(file) };
            }
            catch (Exception)
            {
                return;
            }
            lock (lockObj)
            {
                newCache[file] = entry;
                if (!string.IsNullOrWhiteSpace(entry.Guid)) guids.Add(entry.Guid);
                if (++done % 200 == 0) progress?.Report($"掃描模組中…（{done} / {files.Count}）");
            }
        });

        SaveCache(newCache);
        return guids;
    }

    /// <summary>讀 zip 裡 manifest.xml 的 guid；優先用根目錄那份。</summary>
    private static string? ReadGuid(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault(e => e.Name.Equals("manifest.xml", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            using var s = entry.Open();
            // StreamReader 會依 BOM 判斷 UTF-8 / UTF-16
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var xml = reader.ReadToEnd();
            // 有些 manifest 的 XML 格式不完全正確，直接抓 guid 標籤比解析整份 XML 可靠
            var m = GuidTag().Match(xml);
            return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"<guid>\s*(.*?)\s*</guid>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex GuidTag();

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
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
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

/// <summary>一個缺少的模組，以及用到它的卡片。</summary>
public sealed class MissingMod(string guid)
{
    public string Guid { get; } = guid;
    public List<Card> Cards { get; } = [];
    public SortedSet<string> Properties { get; } = new(StringComparer.Ordinal);

    public int CardCount => Cards.Count;
    public string CardNames => string.Join("、", Cards.Select(c => c.DisplayName));
    public string PropertyText => string.Join("、", Properties);
}

public static class MissingModChecker
{
    /// <summary>比對卡片用到的模組和已安裝的模組，傳回缺少的模組（用到的卡多的在前）。</summary>
    public static List<MissingMod> Check(IEnumerable<(Card Card, IReadOnlyList<ModUsage> Mods)> cards, HashSet<string> installed)
    {
        var missing = new Dictionary<string, MissingMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (card, mods) in cards)
        foreach (var m in mods)
        {
            if (installed.Contains(m.Guid)) continue;
            if (!missing.TryGetValue(m.Guid, out var mm)) missing[m.Guid] = mm = new MissingMod(m.Guid);
            if (!mm.Cards.Contains(card)) mm.Cards.Add(card);
            if (m.Property != null) mm.Properties.Add(m.Property);
        }
        return missing.Values
            .OrderByDescending(m => m.CardCount)
            .ThenBy(m => m.Guid, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
