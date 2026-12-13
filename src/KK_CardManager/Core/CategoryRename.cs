using System.IO;

namespace KK_CardManager.Core;

/// <summary>類別（大分類）改名：改設定裡的名稱，資料夾跟著名稱時連資料夾一起改名。</summary>
public static class CategoryRename
{
    /// <summary>檢查類別名稱，傳回去掉前後空白的名稱。</summary>
    public static string CheckName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("類別名稱不能是空的");
        if (name.IndexOfAny(['[', ']', ',', '/', '\\']) >= 0)
            throw new InvalidOperationException($"類別名稱不能包含 [ ] , / \\：{name}");
        return name;
    }

    /// <summary>
    /// 把 <paramref name="cat"/> 改名為 <paramref name="newName"/>。資料夾和名稱相同時資料夾一起改名，
    /// 放在裡面的最愛、測試資料夾設定跟著改，指向裡面的最愛項目 junction 重建；
    /// 欄位順序、寬度、隱藏和左側樹的選取、展開記錄對應到新名稱。
    /// <paramref name="root"/> 是區塊根目錄，null 時只改設定。傳回無法重建的最愛項目。
    /// </summary>
    public static List<string> Rename(SectionConfig section, string? root, CategoryConfig cat, string newName)
    {
        newName = CheckName(newName);
        var oldName = cat.Name;
        if (newName == oldName) return [];
        if (section.Categories.Any(c => c != cat && c.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"類別名稱重複：{newName}");

        var failed = new List<string>();
        if (cat.Folder == oldName)
        {
            var newFolder = FileUtil.CheckItemPath(newName);
            bool caseOnly = newFolder.Equals(cat.Folder, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly)
            {
                if (section.Categories.Any(c => c != cat && c.Folder.Equals(newFolder, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"資料夾重複：{newFolder}");
                if (newFolder.Equals(section.InboxFolder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("類別資料夾不能和測試資料夾相同");
                if (newFolder.Equals(section.EffectiveFavoriteFolder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("類別資料夾不能和最愛資料夾相同");
            }

            var oldDir = root == null ? null : Path.Combine(root, cat.Folder);
            var newDir = root == null ? null : Path.Combine(root, newFolder);
            if (!caseOnly && newDir != null && Path.Exists(newDir))
                throw new InvalidOperationException($"{newDir} 已經存在，無法把 {cat.Folder} 改名過去");
            if (oldDir != null && Directory.Exists(oldDir))
            {
                var oldReal = HardLink.GetFinalPath(oldDir);
                if (caseOnly)
                {
                    // 只改大小寫時先移到暫時名稱，避免被當成同一個路徑
                    var tmp = oldDir + ".rename-" + Guid.NewGuid().ToString("N")[..8];
                    Directory.Move(oldDir, tmp);
                    try
                    {
                        Directory.Move(tmp, newDir!);
                    }
                    catch (Exception)
                    {
                        // 移不過去就移回原名，不要讓資料夾停在暫時名稱
                        try { Directory.Move(tmp, oldDir); }
                        catch (Exception) { }
                        throw;
                    }
                }
                else
                {
                    Directory.Move(oldDir, newDir!);
                }
                MoveFolderSettings(section, cat.Folder, newFolder);
                cat.Folder = newFolder;
                failed = RetargetJunctions(section, root!, [oldReal, oldDir], newDir!);
            }
            else
            {
                MoveFolderSettings(section, cat.Folder, newFolder);
                cat.Folder = newFolder;
            }
        }

        cat.Name = newName;
        RemapKeys(section, oldName, newName);
        return failed;
    }

    /// <summary>測試、最愛資料夾放在類別資料夾裡時，設定換成新的資料夾路徑。</summary>
    private static void MoveFolderSettings(SectionConfig section, string oldFolder, string newFolder)
    {
        string? Map(string path) =>
            path.StartsWith(oldFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? newFolder + path[oldFolder.Length..]
                : null;
        if (Map(section.InboxFolder) is { } inbox) section.InboxFolder = inbox;
        if (Map(section.EffectiveFavoriteFolder) is { } fav) section.FavoriteFolder = fav;
    }

    /// <summary>最愛資料夾和各類別的最愛項目資料夾裡，指向舊類別資料夾的 junction 改指向新資料夾。</summary>
    private static List<string> RetargetJunctions(SectionConfig section, string root, string[] oldDirs, string newDir)
    {
        var failed = new List<string>();
        var fav = section.EffectiveFavoriteFolder;
        if (fav.Length == 0) return failed;
        var favDir = Path.Combine(root, fav);
        var favName = Path.GetFileName(Path.TrimEndingDirectorySeparator(favDir));
        var dirs = section.Categories
            .Select(c => Path.Combine(c.Folder.Length == 0 ? root : Path.Combine(root, c.Folder), favName))
            .Append(favDir)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists);

        string newReal;
        try { newReal = HardLink.GetFinalPath(newDir); }
        catch (Exception) { newReal = newDir; }

        foreach (var dir in dirs)
        {
            // 資料夾已經改名了，這裡失敗不能丟出例外，否則設定會停在改到一半的狀態
            List<DirectoryInfo> subs;
            try
            {
                subs = new DirectoryInfo(dir).EnumerateDirectories().ToList();
            }
            catch (Exception ex)
            {
                failed.Add($"{dir}：{ex.Message}");
                continue;
            }
            foreach (var d in subs)
            {
                string? target;
                try { target = d.LinkTarget; }
                catch (Exception) { continue; }
                if (target == null) continue;
                if (target.StartsWith(@"\??\")) target = target[4..];
                var old = oldDirs.FirstOrDefault(o => IsSameOrUnder(target, o));
                if (old == null) continue;
                var newTarget = newReal + Path.TrimEndingDirectorySeparator(target)[Path.TrimEndingDirectorySeparator(old).Length..];
                try
                {
                    Directory.Delete(d.FullName);
                    HardLink.CreateJunction(d.FullName, newTarget);
                }
                catch (Exception ex)
                {
                    failed.Add($"{d.FullName}：{ex.Message}");
                }
            }
        }
        return failed;
    }

    private static bool IsSameOrUnder(string path, string dir)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        dir = Path.TrimEndingDirectorySeparator(dir);
        return path.Equals(dir, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>欄位和左側樹節點的 key 含有類別名稱（cat:、none:、item:），換成新名稱。</summary>
    public static string RemapKey(string key, string oldName, string newName) =>
        key == "cat:" + oldName ? "cat:" + newName
        : key == "none:" + oldName ? "none:" + newName
        : key.StartsWith($"item:{oldName}:", StringComparison.Ordinal) ? $"item:{newName}:" + key[$"item:{oldName}:".Length..]
        : key;

    private static void RemapKeys(SectionConfig section, string oldName, string newName)
    {
        string Map(string k) => RemapKey(k, oldName, newName);
        section.ColumnOrder = section.ColumnOrder.Select(Map).ToList();
        section.HiddenColumns = section.HiddenColumns.Select(Map).ToList();
        section.ColumnWidths = section.ColumnWidths.ToDictionary(kv => Map(kv.Key), kv => kv.Value);
        if (section.SortKey is { } sort) section.SortKey = Map(sort);
        if (section.LastFilter is { } last) section.LastFilter = Map(last);
        section.ExpandedNodes = section.ExpandedNodes?.Select(Map).ToList();
    }
}
