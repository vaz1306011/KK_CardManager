using System.IO;

namespace KK_CardManager.Core;

public static class FileUtil
{
    /// <summary>
    /// 在目錄裡找一個可用的檔名，同名時改成「名稱 (2).png」。
    /// <paramref name="reuse"/> 回傳 true 的既有檔案會直接沿用。
    /// </summary>
    public static string FreePath(string dir, string fileName, Func<string, bool>? reuse = null)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 1; ; i++)
        {
            var p = Path.Combine(dir, i == 1 ? fileName : $"{name} ({i}){ext}");
            if (!File.Exists(p) || (reuse?.Invoke(p) ?? false)) return p;
        }
    }

    /// <summary>檢查項目名稱，可用 / 或 \ 分層（例如 #遊戲/某作品）。</summary>
    public static string CheckItemPath(string item)
    {
        var parts = item.Split('/', '\\').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0)
            throw new InvalidOperationException("項目名稱不能是空的");
        foreach (var p in parts)
            if (p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p is "." or ".." || p.EndsWith('.'))
                throw new InvalidOperationException($"項目名稱含有不能當資料夾名稱的字元：{p}");
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    public static bool SameContent(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        using var sa = fa.OpenRead();
        using var sb = fb.OpenRead();
        var ba = new byte[81920];
        var bb = new byte[81920];
        while (true)
        {
            int na = sa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false);
            int nb = sb.ReadAtLeast(bb, bb.Length, throwOnEndOfStream: false);
            if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb))) return false;
            if (na == 0) return true;
        }
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{(v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.#") : v.ToString("0.##"))} {units[u]}";
    }
}
