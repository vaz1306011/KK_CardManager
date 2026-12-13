using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace KK_CardManager.Core;

/// <summary>
/// 場景卡的場景時間：Timeline 外掛設定的動畫長度（秒）。
/// Timeline 把資料以 XML 字串存在場景卡最後面的外掛資料裡，開頭是 &lt;root duration="秒數"。
/// </summary>
public static class SceneTime
{
    private static readonly byte[] Needle = "<root duration=\""u8.ToArray();

    /// <summary>秒數字串最多讀這麼多位元組。</summary>
    private const int MaxValueLength = 32;

    private const int ChunkSize = 1 << 20;

    /// <summary>
    /// 場景卡的動畫長度（秒）；沒有 Timeline 資料時為 null。讀不到檔案時丟出例外。
    /// 外掛資料在檔尾，場景卡常有幾十 MB，所以從後面一段一段往前找，通常讀一兩 MB 就找到。
    /// </summary>
    public static double? Read(string path, int chunkSize = ChunkSize)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var br = new BinaryReader(fs);
        if (!CardReader.SkipPng(br)) return null;
        long start = fs.Position;

        // 每段多讀一點和後一段重疊，跨段的資料才找得到
        var buffer = new byte[chunkSize + Needle.Length + MaxValueLength];
        for (long end = fs.Length; end > start; end -= chunkSize)
        {
            long from = Math.Max(start, end - chunkSize);
            fs.Position = from;
            int read = fs.ReadAtLeast(buffer, (int)Math.Min(buffer.Length, fs.Length - from), throwOnEndOfStream: false);
            var span = buffer.AsSpan(0, read);
            int i = span.LastIndexOf(Needle);
            if (i >= 0) return Parse(span[(i + Needle.Length)..]);
        }
        return null;
    }

    private static double? Parse(ReadOnlySpan<byte> value)
    {
        int len = value[..Math.Min(value.Length, MaxValueLength)].IndexOf((byte)'"');
        if (len <= 0) return null;
        return double.TryParse(Encoding.ASCII.GetString(value[..len]), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
               && double.IsFinite(seconds) && seconds >= 0
            ? seconds
            : null;
    }

    /// <summary>清單顯示用的「分:秒」，不到一秒的部分最多兩位，例如 00:10、01:05.5。</summary>
    public static string Format(double seconds)
    {
        var total = Math.Round((decimal)seconds, 2, MidpointRounding.AwayFromZero);
        var minutes = Math.Floor(total / 60);
        return string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{total - minutes * 60:00.##}");
    }
}

/// <summary>
/// 每張場景卡的場景時間快取（依檔案路徑、大小、修改時間），清單的「場景時間」欄用；
/// 大量卡片時第二次以後只需要比對檔案資訊。
/// </summary>
public static class SceneTimeCache
{
    private sealed class Entry
    {
        public long Size { get; set; }
        public long Modified { get; set; }
        public double? Seconds { get; set; }
    }

    private static string CachePath => Path.Combine(AppPaths.LocalData, "scene-time-cache.json");

    private static readonly object Lock = new();
    private static readonly object SaveLock = new();
    private static Dictionary<string, Entry>? _cache;
    private static bool _dirty;

    /// <summary>場景卡的動畫長度（秒），沒有時為 null；檔案沒變就用快取，否則重讀卡片。</summary>
    public static double? Get(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            var (size, modified) = (fi.Length, fi.LastWriteTimeUtc.Ticks);
            lock (Lock)
            {
                _cache ??= Load();
                if (_cache.TryGetValue(path, out var e) && e.Size == size && e.Modified == modified) return e.Seconds;
            }
            var seconds = SceneTime.Read(path);
            lock (Lock)
            {
                _cache[path] = new Entry { Size = size, Modified = modified, Seconds = seconds };
                _dirty = true;
            }
            return seconds;
        }
        catch (Exception)
        {
            // 暫時讀不到（例如正在被改寫）不記進快取，下次再讀
            return null;
        }
    }

    /// <summary>有新讀的卡才寫回檔案。</summary>
    public static void Save()
    {
        lock (SaveLock)
        {
            try
            {
                string json;
                lock (Lock)
                {
                    if (!_dirty || _cache == null) return;
                    json = JsonSerializer.Serialize(_cache);
                    _dirty = false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                var temp = CachePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, CachePath, overwrite: true);
            }
            catch (Exception)
            {
                // 快取寫不進去只會讓下次讀取慢一點
            }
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
