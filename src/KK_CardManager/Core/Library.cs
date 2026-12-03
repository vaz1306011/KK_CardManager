using System.IO;

namespace KK_CardManager.Core;

/// <summary>
/// 一個區塊（例如 UserData\chara\female）裡的所有卡片。
/// 資料夾結構本身就是資料：類別資料夾\項目\卡片.png 代表卡片有這個 tag，
/// 同一張卡的多個位置用硬連結指向同一個實體檔案。
/// </summary>
public sealed class Library
{
    private static readonly EnumerationOptions Enum = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // 不跟進 junction / symlink，避免同一個資料夾被算兩次
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    private readonly Dictionary<FileKey, Card> _byKey = [];

    public SectionConfig Section { get; }
    public string Root { get; }
    public string InboxDir => Combine(Root, Section.InboxFolder);
    public IReadOnlyList<CategoryConfig> Categories => Section.Categories;

    public List<Card> Cards { get; } = [];

    /// <summary>每個類別的所有項目（相對於類別資料夾的路徑，例如 #遊戲\某作品）。</summary>
    public Dictionary<string, List<string>> Items { get; } = [];

    /// <summary>掃描時讀不到的檔案。</summary>
    public List<string> Errors { get; } = [];

    private Library(SectionConfig section, string root)
    {
        Section = section;
        Root = root;
    }

    public static Library Load(SectionConfig section, string userData)
    {
        var lib = new Library(section, Path.GetFullPath(Path.Combine(userData, section.Path)));
        foreach (var cat in section.Categories) lib.Items[cat.Name] = [];
        if (!Directory.Exists(lib.Root)) return lib;

        foreach (var cat in section.Categories)
            lib.Items[cat.Name] = lib.ScanItems(cat);

        foreach (var file in Directory.EnumerateFiles(lib.Root, "*.png", Enum))
        {
            try
            {
                lib.AddPath(file);
            }
            catch (Exception ex)
            {
                lib.Errors.Add($"{file}：{ex.Message}");
            }
        }
        return lib;
    }

    private static string Combine(string a, string b) => b.Length == 0 ? a : Path.Combine(a, b);

    public string CategoryDir(CategoryConfig cat) => Combine(Root, cat.Folder);

    private List<string> ScanItems(CategoryConfig cat)
    {
        var dir = CategoryDir(cat);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir, "*", Enum)
            .Select(d => Path.GetRelativePath(dir, d))
            .Where(rel => cat.Folder.Length > 0 || !IsReservedTopFolder(rel))
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>類別資料夾是區塊根目錄時，其他類別和未分類的資料夾不算項目。</summary>
    private bool IsReservedTopFolder(string relToRoot)
    {
        var top = relToRoot.Split(Path.DirectorySeparatorChar)[0];
        return top.Equals(Section.InboxFolder, StringComparison.OrdinalIgnoreCase)
               || Section.Categories.Any(c => c.Folder.Length > 0 && top.Equals(c.Folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>路徑屬於哪個類別的哪個項目。</summary>
    private (CategoryConfig Cat, string Item)? Classify(string path)
    {
        var relDir = Path.GetRelativePath(Root, Path.GetDirectoryName(path)!);
        if (relDir == ".") return null;

        foreach (var cat in Section.Categories.Where(c => c.Folder.Length > 0))
        {
            var prefix = cat.Folder + Path.DirectorySeparatorChar;
            if (relDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return (cat, relDir[prefix.Length..]);
        }
        var rootCat = Section.Categories.FirstOrDefault(c => c.Folder.Length == 0);
        if (rootCat != null && !IsReservedTopFolder(relDir))
            return (rootCat, relDir);
        return null;
    }

    private Card AddPath(string path)
    {
        var key = HardLink.GetKey(path);
        if (!_byKey.TryGetValue(key, out var card))
        {
            card = new Card(key, path);
            _byKey[key] = card;
            Cards.Add(card);
        }
        if (!card.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            card.Paths.Add(path);
        RebuildTags(card);
        return card;
    }

    private void RebuildTags(Card card)
    {
        var tags = new Dictionary<string, List<string>>();
        foreach (var p in card.Paths)
        {
            if (Classify(p) is not var (cat, item)) continue;
            if (!tags.TryGetValue(cat.Name, out var list)) tags[cat.Name] = list = [];
            if (!list.Contains(item, StringComparer.OrdinalIgnoreCase)) list.Add(item);
        }
        card.SetTags(tags);
    }

    #region 匯入

    /// <summary>
    /// 匯入外部的卡片：內容和既有卡片相同就回傳既有卡片，否則複製到未分類資料夾。
    /// </summary>
    public (Card Card, bool IsNew) Import(string source)
    {
        var full = Path.GetFullPath(source);
        if (full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && _byKey.TryGetValue(HardLink.GetKey(full), out var inside))
            return (inside, false);

        var size = new FileInfo(full).Length;
        foreach (var c in Cards.Where(c => c.Size == size))
            if (FileUtil.SameContent(full, c.Paths[0]))
                return (c, false);

        Directory.CreateDirectory(InboxDir);
        var target = FileUtil.FreePath(InboxDir, Path.GetFileName(full));
        File.Copy(full, target);
        File.SetCreationTime(target, DateTime.Now); // 匯入時間
        return (AddPath(target), true);
    }

    #endregion

    #region tag

    /// <summary>
    /// 設定卡片在某類別的項目（null 代表拿掉）。先建新連結再刪舊的，任何時候都至少留著一份檔案。
    /// </summary>
    public void SetTag(Card card, CategoryConfig cat, string? item)
    {
        var oldLinks = card.Paths.Where(p => Classify(p)?.Cat == cat).ToList();
        string? keep = null;

        if (item != null)
        {
            item = FileUtil.CheckItemPath(item);
            var dir = Path.Combine(CategoryDir(cat), item);
            keep = oldLinks.FirstOrDefault(p =>
                string.Equals(Path.GetDirectoryName(p), dir, StringComparison.OrdinalIgnoreCase));
            if (keep == null)
            {
                Directory.CreateDirectory(dir);
                keep = FileUtil.FreePath(dir, card.FileName, p => HardLink.GetKey(p) == card.Key);
                if (!File.Exists(keep)) HardLink.Create(keep, card.Paths[0]);
                if (!card.Paths.Contains(keep, StringComparer.OrdinalIgnoreCase)) card.Paths.Add(keep);
                AddItem(cat, item);
            }
        }

        var remove = oldLinks.Where(p => p != keep).ToList();
        if (item != null)
        {
            // 有 tag 了就不用留在未分類
            remove.AddRange(card.Paths.Where(p =>
                string.Equals(Path.GetDirectoryName(p), InboxDir, StringComparison.OrdinalIgnoreCase)));
        }
        else if (remove.Count > 0 && remove.Count == card.Paths.Count)
        {
            // 拿掉最後一個位置前先放回未分類
            Directory.CreateDirectory(InboxDir);
            var inbox = FileUtil.FreePath(InboxDir, card.FileName);
            HardLink.Create(inbox, card.Paths[0]);
            card.Paths.Add(inbox);
        }

        foreach (var p in remove)
        {
            File.Delete(p);
            card.Paths.Remove(p);
        }
        RebuildTags(card);
    }

    private void AddItem(CategoryConfig cat, string item)
    {
        var list = Items[cat.Name];
        var parts = item.Split(Path.DirectorySeparatorChar);
        for (int i = 1; i <= parts.Length; i++)
        {
            var sub = string.Join(Path.DirectorySeparatorChar, parts[..i]);
            if (!list.Contains(sub, StringComparer.OrdinalIgnoreCase)) list.Add(sub);
        }
        list.Sort(StringComparer.CurrentCultureIgnoreCase);
    }

    public void CreateItem(CategoryConfig cat, string item)
    {
        item = FileUtil.CheckItemPath(item);
        Directory.CreateDirectory(Path.Combine(CategoryDir(cat), item));
        AddItem(cat, item);
    }

    #endregion

    /// <summary>把卡片的所有位置移到資源回收筒。</summary>
    public void Delete(Card card)
    {
        foreach (var p in card.Paths.ToList())
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            card.Paths.Remove(p);
        }
        Cards.Remove(card);
        _byKey.Remove(card.Key);
    }
}
