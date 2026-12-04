using System.IO;

namespace KK_CardManager.Core;

/// <summary>把卡片和資料夾改回歷史紀錄裡的狀態。</summary>
internal static class Restorer
{
    /// <summary>
    /// 套用一個動作（復原：改回 Before；重做：改回 After）。
    /// 順序：先建好要有的資料夾，再處理卡片，接著 junction，最後刪掉不該有的空資料夾。
    /// </summary>
    public static List<string> Apply(HistoryEntry entry, bool undo, BlobStore blobs)
    {
        var errors = new List<string>();
        var dirs = entry.Dirs.Select(d => undo ? (From: d.After, To: d.Before) : (From: d.Before, To: d.After)).ToList();

        foreach (var (_, to) in dirs.Where(d => d.To is { Exists: true, Target: null }).OrderBy(d => d.To.Path.Length))
        {
            Try(errors, to.Path, () =>
            {
                Directory.CreateDirectory(to.Path);
                RestoreUrl(to.Path, to.Url);
            });
        }

        foreach (var c in entry.Cards)
            Try(errors, c.Name, () => RestoreCard(c.Name, undo ? c.After : c.Before, undo ? c.Before : c.After, blobs, errors));

        foreach (var (from, to) in dirs)
        {
            if (to is { Exists: true, Target: { } target })
            {
                Try(errors, to.Path, () =>
                {
                    var di = new DirectoryInfo(to.Path);
                    if (di.Exists && di.LinkTarget != null)
                    {
                        if (SameTarget(di.FullName, target)) return;
                        Directory.Delete(di.FullName);
                    }
                    else if (di.Exists)
                    {
                        throw new IOException("位置上已經有一般資料夾，無法還原最愛項目");
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(to.Path)!);
                    HardLink.CreateJunction(to.Path, target);
                });
            }
            else if (!to.Exists && from.Target != null)
            {
                Try(errors, to.Path, () =>
                {
                    var di = new DirectoryInfo(to.Path);
                    // 只刪 junction 本身，不會動到它指向的資料夾
                    if (di.Exists && di.LinkTarget != null) Directory.Delete(di.FullName);
                });
            }
        }

        foreach (var (from, to) in dirs.Where(d => !d.To.Exists && d.From is { Exists: true, Target: null })
                     .OrderByDescending(d => d.To.Path.Length))
        {
            Try(errors, to.Path, () =>
            {
                var di = new DirectoryInfo(to.Path);
                // 裡面還有東西（例如之後放進去的檔案）就留著
                if (di.Exists && di.LinkTarget == null && !di.EnumerateFileSystemInfos().Any()) di.Delete();
            });
        }
        return errors;
    }

    private static void Try(List<string> errors, string name, Action action)
    {
        try { action(); }
        catch (Exception ex) { errors.Add($"{name}：{ex.Message}"); }
    }

    private static bool SameTarget(string link, string target)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(HardLink.GetFinalPath(link)),
                Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void RestoreUrl(string path, string? url)
    {
        if (SiteUrl.Read(path) == url) return;
        if (url == null) SiteUrl.Remove(path);
        else SiteUrl.Write(path, url);
    }

    /// <summary>把一張卡從 <paramref name="from"/> 改成 <paramref name="to"/>（null 代表不存在）。</summary>
    private static void RestoreCard(string name, CardState? from, CardState? to, BlobStore blobs, List<string> errors)
    {
        // 現在的檔案：from 記的位置裡還在、而且是同一個檔案的
        var current = from?.Paths.Where(File.Exists).ToList() ?? [];
        string? anchor = current.FirstOrDefault();
        if (anchor != null)
        {
            var k = HardLink.GetKey(anchor);
            current = current.Where(p => HardLink.GetKey(p) == k).ToList();
        }

        if (to == null)
        {
            if (anchor == null) return;
            // 刪掉前先備份，重做時才能放回來
            if (from is { Stored: false })
            {
                from.Hash = blobs.Put(anchor);
                from.Stored = true;
            }
            foreach (var p in current) DeleteLink(p);
            return;
        }

        bool rewrote = false;
        if (anchor == null)
        {
            // 檔案已經不在了（被刪掉）：從備份放回第一個位置
            if (to.Hash == null || !to.Stored || !blobs.Has(to.Hash))
                throw new IOException("檔案已經不在了，也沒有備份可以放回來");
            anchor = to.Paths[0];
            if (File.Exists(anchor)) throw new IOException($"位置上已經有別的檔案：{anchor}");
            Directory.CreateDirectory(Path.GetDirectoryName(anchor)!);
            File.Copy(blobs.PathOf(to.Hash), anchor);
            current = [anchor];
            rewrote = true;
        }
        else if (to.Hash != null && !to.ContentLost && BlobStore.HashOf(anchor) != to.Hash)
        {
            if (!to.Stored || !blobs.Has(to.Hash)) throw new IOException("沒有備份到要還原的內容");
            // 改寫前先把現在的內容備份起來，重做時才能改回來
            if (from is { Stored: false })
            {
                from.Hash = blobs.Put(anchor);
                from.Stored = true;
            }
            WriteInPlace(anchor, blobs.PathOf(to.Hash));
            rewrote = true;
        }

        var key = HardLink.GetKey(anchor);
        foreach (var p in to.Paths)
        {
            // 只差大小寫的位置直接改名
            var sameName = current.FirstOrDefault(c => string.Equals(c, p, StringComparison.OrdinalIgnoreCase));
            if (sameName != null)
            {
                if (sameName != p) MoveCaseOnly(sameName, p);
                continue;
            }
            if (File.Exists(p))
            {
                if (HardLink.GetKey(p) != key) errors.Add($"{name}：{p} 已經有別的檔案，這個位置沒有還原");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            HardLink.Create(p, anchor);
        }
        foreach (var p in current.Where(p => !to.Paths.Contains(p, StringComparer.OrdinalIgnoreCase)))
            DeleteLink(p);

        var path = to.Paths.FirstOrDefault(File.Exists);
        if (path == null) return;
        if (to.UrlKnown) RestoreUrl(path, to.Url);
        var fi = new FileInfo(path);
        if (rewrote)
        {
            if (fi.IsReadOnly) fi.IsReadOnly = false;
            fi.CreationTimeUtc = to.CreateUtc;
            fi.LastWriteTimeUtc = to.WriteUtc;
            fi.Refresh();
        }
        if (fi.IsReadOnly != to.ReadOnly) fi.IsReadOnly = to.ReadOnly;
    }

    /// <summary>直接改寫檔案內容，所有硬連結一起更新。</summary>
    private static void WriteInPlace(string target, string source)
    {
        FileUtil.WithWritable(target, () =>
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(target, FileMode.Truncate, FileAccess.Write, FileShare.Read | FileShare.Delete);
            input.CopyTo(output);
        });
    }

    /// <summary>刪掉一個位置；唯讀時先拿掉唯讀（硬連結共用屬性，最後會依狀態設回）。</summary>
    private static void DeleteLink(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return;
        if (fi.IsReadOnly) fi.IsReadOnly = false;
        fi.Delete();
    }

    private static void MoveCaseOnly(string from, string to)
    {
        var tmp = from + ".rename-" + Guid.NewGuid().ToString("N")[..8];
        File.Move(from, tmp);
        File.Move(tmp, to);
    }
}
