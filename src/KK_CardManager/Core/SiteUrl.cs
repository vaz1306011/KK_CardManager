using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace KK_CardManager.Core;

/// <summary>
/// 卡片和項目對應的網站。網址存在檔案 / 資料夾的 NTFS 替代資料流裡，
/// 所以改名、搬動、硬連結都會跟著走。空的資料流代表手動清除過，不再自動比對。
/// </summary>
public static partial class SiteUrl
{
    private const string Stream = ":KK_CardManager.Url";

    [GeneratedRegex(@"^KK_(\d+)(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex BepisPattern();

    [GeneratedRegex(@"^(\d+)_p\d+(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex PixivPattern();

    /// <summary>依檔名自動比對網站，例如 KK_014000.png、125552181_p4.png。</summary>
    public static string? Match(string fileName)
    {
        if (BepisPattern().Match(fileName) is { Success: true } b)
            return $"https://db.bepis.moe/koikatsu/view/{b.Groups[1].Value}";
        if (PixivPattern().Match(fileName) is { Success: true } p)
            return $"https://www.pixiv.net/artworks/{p.Groups[1].Value}";
        return null;
    }

    /// <summary>
    /// 讀取存好的網址；沒有存過為 null，手動清除過為空字串。
    /// 內容不是 http / https 網址時當作沒有存過，避免把其他東西交給系統開啟。
    /// </summary>
    public static string? Read(string path)
    {
        string text;
        try
        {
            using var fs = new FileStream(path + Stream, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            text = reader.ReadToEnd().Trim();
        }
        catch (Exception)
        {
            return null;
        }
        return text.Length == 0 || IsWebUrl(text) ? text : null;
    }

    /// <summary>是不是 http / https 的完整網址。</summary>
    public static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// 寫入網址（空字串代表清除），不改動檔案 / 資料夾的修改時間。
    /// 唯讀的檔案 / 資料夾無法寫入替代資料流，所以先拿掉唯讀，寫完再設回。
    /// </summary>
    public static void Write(string path, string url)
    {
        if (Directory.Exists(path))
        {
            FileUtil.WithWritable(path, () =>
            {
                var dirTime = Directory.GetLastWriteTimeUtc(path);
                File.WriteAllText(path + Stream, url, new UTF8Encoding(false));
                Directory.SetLastWriteTimeUtc(path, dirTime);
            });
            return;
        }
        FileUtil.WithWritable(path, () =>
        {
            var time = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path + Stream, url, new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, time);
        });
    }

    /// <summary>拿掉存的網址（連同「手動清除過」的記號），之後又會依檔名自動比對；不改動修改時間。</summary>
    public static void Remove(string path)
    {
        if (!Path.Exists(path + Stream)) return;
        bool dir = Directory.Exists(path);
        FileUtil.WithWritable(path, () =>
        {
            var time = dir ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path);
            File.Delete(path + Stream);
            if (dir) Directory.SetLastWriteTimeUtc(path, time);
            else File.SetLastWriteTimeUtc(path, time);
        });
    }

    /// <summary>
    /// 整理使用者輸入的網址：空白代表清除；沒有寫 http(s):// 時補上 https://。
    /// 不是 http / https 網址時丟出例外。
    /// </summary>
    public static string Normalize(string input)
    {
        var s = input.Trim();
        if (s.Length == 0) return "";
        if (!s.Contains("://")) s = "https://" + s;
        if (!IsWebUrl(s))
            throw new InvalidOperationException("只能輸入 http 或 https 網址");
        return s;
    }

    /// <summary>「前往網站」選單的文字，認得的網站直接寫名字，其他附上網域。</summary>
    public static string OpenMenuHeader(string? url)
    {
        if (url == null) return "前往網站";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return $"前往網站（{url}）";
        var host = uri.Host.ToLowerInvariant();
        if (host == "pixiv.net" || host.EndsWith(".pixiv.net")) return "前往 pixiv";
        if (host == "db.bepis.moe") return "前往 BepisDB";
        return $"前往網站（{uri.Host}）";
    }
}
