using System.Diagnostics;
using System.IO;

namespace KK_CardManager.Core;

/// <summary>
/// 一個區塊（例如 UserData\chara\female）裡的所有卡片。
/// 資料夾結構本身就是資料：類別資料夾\項目\卡片.png 代表卡片有這個 tag，
/// 同一張卡的多個位置用硬連結指向同一個實體檔案。
/// 最愛資料夾（例如 作者\#Fevorite）裡的卡片硬連結代表最愛卡片，
/// 各類別資料夾底下同名資料夾（例如 作品\#Fevorite）裡指向項目資料夾的 junction 代表最愛項目（例如最愛作品）。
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

    /// <summary>沒有其他位置、被自動放回未分類資料夾的卡（不是使用者手動移入的）。</summary>
    private readonly HashSet<FileKey> _autoInbox = [];

    /// <summary>最愛項目 → 最愛資料夾裡對應的 junction。</summary>
    private readonly Dictionary<(string Cat, string Item), string> _favoriteItems = new(ItemKeyComparer.Instance);

    public SectionConfig Section { get; }
    public string Root { get; }
    public string InboxDir => Combine(Root, Section.InboxFolder);

    /// <summary>最愛資料夾，沒有設定時為 null。</summary>
    public string? FavoriteDir { get; }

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
        var fav = section.EffectiveFavoriteFolder;
        FavoriteDir = fav.Length > 0 ? Path.Combine(root, fav) : null;
    }

    public static Library Load(SectionConfig section, string userData)
    {
        var root = Path.GetFullPath(Path.Combine(userData, section.Path));
        MigrateInbox(section, root);
        var lib = new Library(section, root);
        foreach (var cat in section.Categories) lib.Items[cat.Name] = [];
        if (!Directory.Exists(lib.Root)) return lib;

        foreach (var cat in section.Categories)
            lib.Items[cat.Name] = lib.ScanItems(cat);
        lib.ScanFavoriteItems();

        // 和上次掃描（包含上次開程式時）一樣的卡不打開，直接用上次讀到的
        var index = CardIndex.Scan(lib.Root);
        foreach (var (file, error) in index.Failures) lib.Errors.Add($"{file}：{error}");
        foreach (var file in index.Files)
        {
            try
            {
                lib.AddScanned(index, file);
            }
            catch (Exception ex)
            {
                lib.Errors.Add($"{file.Path}：{ex.Message}");
            }
        }
        index.Save();
        return lib;
    }

    private static string Combine(string a, string b) => b.Length == 0 ? a : Path.Combine(a, b);

    private static bool SameDir(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string dir) =>
        SameDir(path, dir) || path.StartsWith(Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 測試資料夾的預設名稱從 temp 改成 new：設定還是舊的 temp 時，連遊戲資料夾裡的資料夾一起改名。
    /// new 已經存在或被類別、最愛資料夾用掉時維持 temp。
    /// </summary>
    private static void MigrateInbox(SectionConfig section, string root)
    {
        const string oldName = "temp", newName = SectionConfig.DefaultInboxFolder;
        if (!section.InboxFolder.Equals(oldName, StringComparison.OrdinalIgnoreCase)) return;
        if (section.Categories.Any(c => c.Folder.Equals(newName, StringComparison.OrdinalIgnoreCase))
            || section.EffectiveFavoriteFolder.Equals(newName, StringComparison.OrdinalIgnoreCase)) return;
        var oldDir = Path.Combine(root, oldName);
        var newDir = Path.Combine(root, newName);
        if (Path.Exists(newDir)) return;
        try
        {
            if (Directory.Exists(oldDir)) Directory.Move(oldDir, newDir);
            section.InboxFolder = newName;
        }
        catch (Exception)
        {
            // 改名失敗（例如資料夾正在使用中）就先維持 temp，下次讀取再試
        }
    }

    public string CategoryDir(CategoryConfig cat) => Combine(Root, cat.Folder);

    #region 類別

    /// <summary>新增類別：在區塊根目錄建立同名資料夾；已經有這個資料夾時直接沿用，裡面的子資料夾就是項目。</summary>
    public CategoryConfig AddCategory(string name)
    {
        name = CategoryRename.CheckName(name);
        var folder = FileUtil.CheckItemPath(name);
        if (Categories.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                || c.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"已經有「{name}」這個分類了");
        if (folder.Equals(Section.InboxFolder, StringComparison.OrdinalIgnoreCase)
            || folder.Equals(Section.EffectiveFavoriteFolder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"「{name}」是保留的資料夾名稱");
        EnsureDir(Combine(Root, folder));
        var cat = new CategoryConfig { Name = name, Folder = folder };
        Section.Categories = [.. Categories, cat];
        ReloadCategories();
        return cat;
    }

    /// <summary>刪除類別：只從設定拿掉，資料夾和裡面的卡片都不動。</summary>
    public void RemoveCategory(CategoryConfig cat)
    {
        Section.Categories = Categories.Where(c => c != cat).ToList();
        Items.Remove(cat.Name);
        ReloadCategories();
    }

    /// <summary>
    /// 把類別移到第 <paramref name="slot"/> 個間隔：0 是最前面，類別數是最後面，以移動前的順序算
    /// （例如拖到第 2 個類別上方就是 2）。
    /// </summary>
    public void MoveCategory(CategoryConfig cat, int slot)
    {
        var list = Categories.ToList();
        int from = list.IndexOf(cat);
        if (from < 0 || slot < 0 || slot > list.Count) return;
        list.RemoveAt(from);
        list.Insert(slot > from ? slot - 1 : slot, cat);
        Section.Categories = list;
    }

    /// <summary>類別增減後，重新整理項目、最愛項目和卡片的 tag。</summary>
    private void ReloadCategories()
    {
        foreach (var cat in Categories) Items[cat.Name] = ScanItems(cat);
        _favoriteItems.Clear();
        ScanFavoriteItems();
        foreach (var card in Cards) RebuildTags(card);
    }

    #endregion

    private List<string> ScanItems(CategoryConfig cat)
    {
        var dir = CategoryDir(cat);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir, "*", Enum)
            .Where(d => FavoriteDir == null || (!IsUnder(d, FavoriteDir) && !IsUnder(d, ItemFavoriteDir(cat)!)))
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

    /// <summary>資料夾（相對於區塊根目錄）屬於哪個類別的哪個項目。</summary>
    private (CategoryConfig Cat, string Item)? ClassifyDir(string relDir)
    {
        if (relDir == "." || relDir.StartsWith("..")) return null;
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

    /// <summary>檔案屬於哪個類別的哪個項目；最愛資料夾（包含各類別的最愛項目資料夾）裡的檔案不算任何項目。</summary>
    private (CategoryConfig Cat, string Item)? Classify(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        if (SameDir(dir, FavoriteDir) || Categories.Any(c => SameDir(dir, ItemFavoriteDir(c)))) return null;
        return ClassifyDir(Path.GetRelativePath(Root, dir));
    }

    private bool IsFavoriteLink(string path) => SameDir(Path.GetDirectoryName(path), FavoriteDir);

    private bool IsInboxLink(string path) => SameDir(Path.GetDirectoryName(path), InboxDir);

    private bool IsChara => Section.CardType == CardType.Chara;

    /// <summary>加入一個新的位置（匯入的卡），直接讀檔案。</summary>
    private Card AddPath(string path)
    {
        var key = HardLink.GetKey(path);
        if (!_byKey.TryGetValue(key, out var card))
            card = AddCard(new Card(key, path), CardIndex.ReadDetails(path, IsChara));
        return AddLocation(card, path);
    }

    /// <summary>加入掃描到的位置。</summary>
    private void AddScanned(CardIndex index, IndexedFile file)
    {
        if (!_byKey.TryGetValue(file.Key, out var card))
            card = AddCard(new Card(file.Key, file.Path, file.Size, file.WriteUtc, file.CreateUtc),
                index.Details(file, IsChara));
        AddLocation(card, file.Path);
    }

    private Card AddCard(Card card, CardDetails details)
    {
        if (IsChara)
        {
            card.GameName = details.Name;
            card.IsSunshine = details.IsSunshine;
        }
        card.Url = LoadUrl(details.StoredUrl, card.FileName);
        _byKey[card.Key] = card;
        Cards.Add(card);
        return card;
    }

    private Card AddLocation(Card card, string path)
    {
        if (!card.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            card.Paths.Add(path);
        RebuildTags(card);
        return card;
    }

    /// <summary>
    /// 讀取卡片存好的網址；沒存過時依檔名自動比對（掃描時不寫入，改名前才存起來）。
    /// </summary>
    private string? LoadUrl(string? stored, string fileName)
    {
        if (stored == null) return AutoUrl(fileName);
        // 測試版會把角色卡的網址自動寫到場景 / 服裝卡上，這種不算
        if (Section.CardType != CardType.Chara && stored == SiteUrl.Match(fileName)) return null;
        return stored.Length > 0 ? stored : null;
    }

    /// <summary>依檔名自動比對的網址；自動比對的網站都是角色卡，其他區塊不比對。</summary>
    private string? AutoUrl(string fileName) =>
        Section.CardType == CardType.Chara ? SiteUrl.Match(fileName) : null;

    #region 網站

    /// <summary>設定卡片的網站，空字串代表清除（之後也不會再依檔名自動比對）。</summary>
    public void SetCardUrl(Card card, string input)
    {
        var url = SiteUrl.Normalize(input);
        SiteUrl.Write(card.Paths[0], url);
        card.Url = url.Length > 0 ? url : null;
    }

    public string? GetItemUrl(CategoryConfig cat, string item)
    {
        var url = SiteUrl.Read(Path.Combine(CategoryDir(cat), item));
        return string.IsNullOrEmpty(url) ? null : url;
    }

    /// <summary>設定項目（例如作者）的網站，存在項目資料夾上，空字串代表清除。</summary>
    public void SetItemUrl(CategoryConfig cat, string item, string input)
    {
        var dir = Path.Combine(CategoryDir(cat), item);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"找不到資料夾：{dir}");
        SiteUrl.Write(dir, SiteUrl.Normalize(input));
    }

    #endregion

    private void RebuildTags(Card card)
    {
        var tags = new Dictionary<string, List<string>>();
        foreach (var p in card.Paths)
        {
            if (Classify(p) is not var (cat, item)) continue;
            if (!tags.TryGetValue(cat.Name, out var list)) tags[cat.Name] = list = [];
            if (!list.Contains(item, StringComparer.OrdinalIgnoreCase)) list.Add(item);
        }
        // 固定順序，清單欄位與多張卡的比較才不會因為檔案位置的順序不同而不一樣
        foreach (var list in tags.Values) list.Sort(StringComparer.CurrentCultureIgnoreCase);
        card.SetTags(tags, card.Paths.Any(IsFavoriteLink), card.Paths.Any(IsInboxLink));
    }

    /// <summary>
    /// 先放好 <paramref name="keep"/> 之外要保留的位置，再刪除 <paramref name="remove"/>。
    /// 會刪光所有位置時，先在未分類資料夾留一份。
    /// </summary>
    private void RemoveLinks(Card card, List<string> remove)
    {
        if (remove.Count == 0) return;
        if (card.Paths.All(p => remove.Contains(p, StringComparer.OrdinalIgnoreCase)))
        {
            EnsureDir(InboxDir);
            var inbox = FileUtil.FreePath(InboxDir, card.FileName);
            HardLink.Create(inbox, card.Paths[0]);
            card.Paths.Add(inbox);
            _autoInbox.Add(card.Key);
        }
        else if (remove.Any(IsInboxLink))
        {
            _autoInbox.Remove(card.Key);
        }
        foreach (var p in remove)
        {
            // 硬連結共用屬性，唯讀時先拿掉才刪得掉，刪完再把留下的位置設回唯讀
            FileUtil.WithWritable(p, () => File.Delete(p),
                restore: () => card.Paths.FirstOrDefault(x => !string.Equals(x, p, StringComparison.OrdinalIgnoreCase)));
            card.Paths.Remove(p);
        }
    }

    /// <summary>
    /// 卡片因為拿掉最後一個位置而被自動放回未分類資料夾後，又加上了 tag 或最愛時，
    /// 把自動放的那份拿掉（例如在 tag 選單先取消舊作者、再勾新作者）。手動移入的不動。
    /// </summary>
    private void DropAutoInbox(Card card)
    {
        if (!_autoInbox.Contains(card.Key)) return;
        var links = card.Paths.Where(IsInboxLink).ToList();
        if (links.Count < card.Paths.Count) RemoveLinks(card, links);
        _autoInbox.Remove(card.Key);
    }

    /// <summary>新建資料夾時通知（由上往下），歷史紀錄用來在復原時拿掉這次新建的資料夾。</summary>
    public event Action<string>? DirCreated;

    /// <summary>建立資料夾（含上層），新建的每一層都通知 <see cref="DirCreated"/>。</summary>
    private void EnsureDir(string dir)
    {
        if (Directory.Exists(dir)) return;
        var missing = new List<string>();
        for (var d = Path.GetFullPath(dir); d != null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
        Directory.CreateDirectory(dir);
        if (DirCreated is { } handler)
            foreach (var d in Enumerable.Reverse(missing)) handler(d);
    }

    /// <summary>在資料夾建立卡片的硬連結（已經有就沿用），回傳路徑。</summary>
    private string LinkInto(Card card, string dir)
    {
        var existing = card.Paths.FirstOrDefault(p => SameDir(Path.GetDirectoryName(p), dir));
        if (existing != null) return existing;
        EnsureDir(dir);
        var path = FileUtil.FreePath(dir, card.FileName, p => HardLink.GetKey(p) == card.Key);
        if (!File.Exists(path)) HardLink.Create(path, card.Paths[0]);
        if (!card.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)) card.Paths.Add(path);
        return path;
    }

    #region 匯入

    /// <summary>
    /// 匯入外部的卡片：內容和既有卡片相同就回傳既有卡片，否則複製到未分類資料夾。
    /// </summary>
    public (Card Card, bool IsNew) Import(string source)
    {
        var full = Path.GetFullPath(source);
        if (IsUnder(full, Root) && _byKey.TryGetValue(HardLink.GetKey(full), out var inside))
            return (inside, false);

        var size = new FileInfo(full).Length;
        foreach (var c in Cards.Where(c => c.Size == size))
            if (FileUtil.SameContent(full, c.Paths[0]))
                return (c, false);

        EnsureDir(InboxDir);
        var target = FileUtil.FreePath(InboxDir, Path.GetFileName(full));
        File.Copy(full, target);
        File.SetCreationTime(target, DateTime.Now); // 匯入時間
        return (AddPath(target), true);
    }

    #endregion

    #region tag

    /// <summary>幫卡片加上某類別的一個項目（已經有就不動），同一類別可以有多個項目。</summary>
    public void AddTag(Card card, CategoryConfig cat, string item)
    {
        item = FileUtil.CheckItemPath(item);
        LinkInto(card, Path.Combine(CategoryDir(cat), item));
        AddItem(cat, item);
        DropAutoInbox(card);
        RebuildTags(card);
    }

    /// <summary>拿掉卡片在某類別的一個項目；拿掉後沒有其他位置時放回未分類資料夾。</summary>
    public void RemoveTag(Card card, CategoryConfig cat, string item)
    {
        RemoveLinks(card, card.Paths.Where(p => Classify(p) is var (c, i) && c == cat
            && string.Equals(i, item, StringComparison.OrdinalIgnoreCase)).ToList());
        RebuildTags(card);
    }

    /// <summary>
    /// 把卡片在某類別的項目換成 <paramref name="to"/>：先加上新項目，再拿掉 <paramref name="from"/> 裡的項目
    /// （只拿掉那些項目本身，底下子資料夾的 tag 保留，和左側項目只顯示直接放在裡面的卡片一致）；
    /// <paramref name="from"/> 是 null 時拿掉這個類別其他所有 tag。先加再拿，卡片不會先被放回未分類資料夾。
    /// </summary>
    public void MoveTag(Card card, CategoryConfig cat, IReadOnlyCollection<string>? from, string to)
    {
        AddTag(card, cat, to);
        to = FileUtil.CheckItemPath(to);
        foreach (var t in card.TagsOf(cat.Name).ToList())
            if (!t.Equals(to, StringComparison.OrdinalIgnoreCase)
                && (from == null || from.Any(f => t.Equals(f, StringComparison.OrdinalIgnoreCase))))
                RemoveTag(card, cat, t);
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

    /// <summary>
    /// 建立空的子分類資料夾：<paramref name="parent"/> 是上層項目，null 代表直接建在類別底下。傳回新的項目路徑。
    /// </summary>
    public string CreateItem(CategoryConfig cat, string? parent, string name)
    {
        var item = FileUtil.CheckItemPath(name);
        if (parent != null) item = Path.Combine(parent, item);
        var display = item.Replace('\\', '/');
        var dir = Path.Combine(CategoryDir(cat), item);
        if (cat.Folder.Length == 0 && IsReservedTopFolder(item)
            || FavoriteDir != null && (IsUnder(dir, FavoriteDir) || IsUnder(dir, ItemFavoriteDir(cat)!)))
            throw new InvalidOperationException($"「{display}」是保留的資料夾名稱");
        if (Path.Exists(dir)) throw new InvalidOperationException($"已經有「{display}」了");
        EnsureDir(dir);
        AddItem(cat, item);
        return item;
    }

    /// <summary>項目本身或它底下子資料夾的 tag。</summary>
    private static bool IsItemOrChild(string tag, string item) =>
        tag.Equals(item, StringComparison.OrdinalIgnoreCase)
        || tag.StartsWith(item + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>項目（含子資料夾）裡的卡片。</summary>
    public List<Card> CardsInItem(CategoryConfig cat, string item) =>
        Cards.Where(c => c.TagsOf(cat.Name).Any(t => IsItemOrChild(t, item))).ToList();

    /// <summary>刪除後沒有其他位置、會被放回測試資料夾的卡片。</summary>
    public List<Card> CardsOnlyInItem(CategoryConfig cat, string item)
    {
        var dir = Path.Combine(CategoryDir(cat), item);
        return CardsInItem(cat, item).Where(c => c.Paths.All(p => IsUnder(p, dir))).ToList();
    }

    /// <summary>
    /// 刪除項目（含子資料夾）：移除裡面的卡片連結（沒有其他位置的放回測試資料夾）、
    /// 刪除指向它的最愛 junction，最後刪除資料夾。資料夾裡還有其他檔案時保留資料夾並回傳那些檔案。
    /// </summary>
    public List<string> DeleteItem(CategoryConfig cat, string item)
    {
        var dir = Path.Combine(CategoryDir(cat), item);
        foreach (var card in CardsInItem(cat, item))
        {
            RemoveLinks(card, card.Paths.Where(p => IsUnder(p, dir)).ToList());
            RebuildTags(card);
        }

        foreach (var key in _favoriteItems.Keys.Where(k => k.Cat == cat.Name && IsItemOrChild(k.Item, item)).ToList())
            SetItemFavorite(cat, key.Item, false);

        var leftover = new List<string>();
        if (Directory.Exists(dir))
        {
            // 只在沒有剩下任何檔案（也不含 junction 等連結）時刪除，避免誤刪
            leftover = Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                })
                .Where(p => File.Exists(p) || new DirectoryInfo(p).LinkTarget != null)
                .ToList();
            if (leftover.Count == 0) Directory.Delete(dir, true);
        }

        Items[cat.Name].RemoveAll(i => IsItemOrChild(i, item) && !Directory.Exists(Path.Combine(CategoryDir(cat), i)));
        return leftover;
    }

    /// <summary>
    /// 項目改名（只改最後一層的名稱）：資料夾改名、更新卡片位置與 tag，
    /// 指向它（或底下子資料夾）的最愛 junction 會重建。傳回新的項目路徑和無法重建的最愛項目。
    /// </summary>
    public (string NewItem, List<string> FavoriteErrors) RenameItem(CategoryConfig cat, string item, string newName)
    {
        newName = FileUtil.CheckItemPath(newName);
        if (newName.Contains(Path.DirectorySeparatorChar))
            throw new InvalidOperationException("新名稱不能含有 / 或 \\");
        var sep = item.LastIndexOf(Path.DirectorySeparatorChar);
        var newItem = sep < 0 ? newName : item[..(sep + 1)] + newName;
        if (newItem == item) return (item, []);

        var catDir = CategoryDir(cat);
        var dir = Path.Combine(catDir, item);
        var newDir = Path.Combine(catDir, newItem);
        bool caseOnly = string.Equals(item, newItem, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && Path.Exists(newDir))
            throw new InvalidOperationException($"已經有「{newItem.Replace('\\', '/')}」了");
        if (cat.Folder.Length == 0 && sep < 0 && IsReservedTopFolder(newName))
            throw new InvalidOperationException($"「{newName}」是保留的資料夾名稱");

        string Map(string i) => newItem + i[item.Length..];

        // junction 存的是絕對路徑，資料夾改名後會失效，先拿掉，改完再重建
        var favs = _favoriteItems.Keys.Where(k => k.Cat == cat.Name && IsItemOrChild(k.Item, item)).ToList();
        foreach (var key in favs) SetItemFavorite(cat, key.Item, false);

        try
        {
            if (caseOnly)
            {
                // 只改大小寫時先移到暫時名稱，避免被當成同一個路徑
                var tmp = dir + ".rename-" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(dir, tmp);
                Directory.Move(tmp, newDir);
            }
            else
            {
                Directory.Move(dir, newDir);
            }
        }
        catch
        {
            foreach (var key in favs)
                try { SetItemFavorite(cat, key.Item, true); } catch (Exception) { }
            throw;
        }

        foreach (var card in Cards)
        {
            bool changed = false;
            for (int i = 0; i < card.Paths.Count; i++)
            {
                if (!IsUnder(card.Paths[i], dir)) continue;
                card.Paths[i] = newDir + card.Paths[i][dir.Length..];
                changed = true;
            }
            if (changed) RebuildTags(card);
        }

        var list = Items[cat.Name];
        for (int i = 0; i < list.Count; i++)
            if (IsItemOrChild(list[i], item)) list[i] = Map(list[i]);
        list.Sort(StringComparer.CurrentCultureIgnoreCase);

        var failed = new List<string>();
        foreach (var key in favs)
        {
            try { SetItemFavorite(cat, Map(key.Item), true); }
            catch (Exception ex) { failed.Add($"{Map(key.Item).Replace('\\', '/')}：{ex.Message}"); }
        }
        return (newItem, failed);
    }

    #endregion

    #region 測試資料夾

    /// <summary>
    /// 放入或移出測試資料夾（預設 new）。測試資料夾和 tag、最愛無關，各自獨立保留一份。
    /// 卡片沒有其他位置時不能移出。
    /// </summary>
    public void SetInTest(Card card, bool inTest)
    {
        // 手動移入 / 移出後就是使用者的決定，之後加 tag 不會自動拿掉
        _autoInbox.Remove(card.Key);
        if (inTest)
        {
            LinkInto(card, InboxDir);
        }
        else
        {
            var links = card.Paths.Where(IsInboxLink).ToList();
            if (links.Count > 0 && links.Count == card.Paths.Count)
                throw new InvalidOperationException($"沒有其他位置，不能移出 {Section.InboxFolder}（先設定 tag 或最愛）");
            RemoveLinks(card, links);
        }
        RebuildTags(card);
    }

    #endregion

    #region 最愛

    /// <summary>設定單張卡片是否為最愛：在最愛資料夾放一個硬連結。</summary>
    public void SetCardFavorite(Card card, bool favorite)
    {
        if (FavoriteDir == null) throw new InvalidOperationException("這個區塊沒有設定最愛資料夾");
        if (favorite)
        {
            LinkInto(card, FavoriteDir);
            DropAutoInbox(card);
        }
        else
        {
            RemoveLinks(card, card.Paths.Where(IsFavoriteLink).ToList());
        }
        RebuildTags(card);
    }

    public bool IsFavoriteItem(string cat, string item) => _favoriteItems.ContainsKey((cat, item));

    /// <summary>
    /// 類別的最愛項目資料夾：類別資料夾底下和最愛資料夾同名的資料夾，
    /// 例如最愛資料夾是 作者\#Fevorite 時，最愛作品放在 作品\#Fevorite。沒有設定最愛資料夾時為 null。
    /// </summary>
    public string? ItemFavoriteDir(CategoryConfig cat) =>
        FavoriteDir == null ? null : Path.Combine(CategoryDir(cat), Path.GetFileName(Path.TrimEndingDirectorySeparator(FavoriteDir)));

    /// <summary>
    /// 找出最愛資料夾和各類別最愛項目資料夾裡的 junction，對應回類別項目。
    /// 以前所有最愛項目都放在最愛資料夾，放錯類別的 junction 會搬到該類別自己的最愛項目資料夾。
    /// </summary>
    private void ScanFavoriteItems()
    {
        if (FavoriteDir == null) return;
        string realRoot;
        try { realRoot = HardLink.GetFinalPath(Root); }
        catch (Exception) { return; }

        // 各類別自己的資料夾先掃，同一個項目兩邊都有時以放對位置的為準
        var dirs = Categories.Select(c => ItemFavoriteDir(c)!).Append(FavoriteDir)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists);
        var misplaced = new List<(CategoryConfig Cat, string Item, string Link, string Target)>();
        foreach (var dir in dirs)
        {
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
            {
                if (d.LinkTarget == null) continue;
                try
                {
                    var target = HardLink.GetFinalPath(d.FullName);
                    if (ClassifyDir(Path.GetRelativePath(realRoot, target)) is not var (cat, item)) continue;
                    if (_favoriteItems.ContainsKey((cat.Name, item))) continue;
                    _favoriteItems[(cat.Name, item)] = d.FullName;
                    if (!SameDir(dir, ItemFavoriteDir(cat))) misplaced.Add((cat, item, d.FullName, target));
                }
                catch (Exception ex)
                {
                    Errors.Add($"{d.FullName}：{ex.Message}");
                }
            }
        }

        foreach (var (cat, item, link, target) in misplaced)
        {
            try
            {
                _favoriteItems[(cat.Name, item)] = CreateItemJunction(cat, item, target);
                Directory.Delete(link);
            }
            catch (Exception ex)
            {
                Errors.Add($"{link}：無法搬到 {ItemFavoriteDir(cat)}（{ex.Message}）");
            }
        }
    }

    /// <summary>在類別的最愛項目資料夾建立指向項目資料夾的 junction，同名時加上編號。</summary>
    private string CreateItemJunction(CategoryConfig cat, string item, string target)
    {
        var dir = ItemFavoriteDir(cat)!;
        EnsureDir(dir);
        var name = Path.GetFileName(item);
        var link = Path.Combine(dir, name);
        for (int i = 2; Path.Exists(link); i++) link = Path.Combine(dir, $"{name} ({i})");
        HardLink.CreateJunction(link, target);
        return link;
    }

    /// <summary>
    /// 設定項目（例如某個作者）是否為最愛：在該類別的最愛項目資料夾（例如 作品\#Fevorite）
    /// 放一個指向項目資料夾的 junction。
    /// </summary>
    public void SetItemFavorite(CategoryConfig cat, string item, bool favorite)
    {
        if (FavoriteDir == null) throw new InvalidOperationException("這個區塊沒有設定最愛資料夾");
        var key = (cat.Name, item);
        if (favorite)
        {
            if (_favoriteItems.ContainsKey(key)) return;
            var target = HardLink.GetFinalPath(Path.Combine(CategoryDir(cat), item));
            _favoriteItems[key] = CreateItemJunction(cat, item, target);
        }
        else if (_favoriteItems.TryGetValue(key, out var link))
        {
            // 只刪除 junction 本身，不會動到目標資料夾
            if (new DirectoryInfo(link).LinkTarget == null)
                throw new InvalidOperationException($"{link} 不是 junction，不刪除");
            Directory.Delete(link);
            _favoriteItems.Remove(key);
        }
    }

    private sealed class ItemKeyComparer : IEqualityComparer<(string Cat, string Item)>
    {
        public static readonly ItemKeyComparer Instance = new();

        public bool Equals((string Cat, string Item) x, (string Cat, string Item) y) =>
            x.Cat == y.Cat && string.Equals(x.Item, y.Item, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Cat, string Item) k) =>
            HashCode.Combine(k.Cat, StringComparer.OrdinalIgnoreCase.GetHashCode(k.Item));
    }

    #endregion

    #region 改名

    /// <summary>
    /// 修改檔案名稱：卡片的每個位置（硬連結）都改成同一個新檔名，副檔名維持不變。
    /// 任何一個位置已經有同名檔案時整個取消；改到一半失敗會把已改的改回來。
    /// </summary>
    public void RenameFile(Card card, string newName)
    {
        var ext = Path.GetExtension(card.FileName);
        newName = newName.Trim();
        if (ext.Length > 0 && newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            newName = newName[..^ext.Length].TrimEnd();
        if (newName.Length == 0)
            throw new InvalidOperationException("檔名不能是空的");
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.EndsWith('.'))
            throw new InvalidOperationException("檔名含有不能使用的字元");
        newName += ext;

        // 依檔名自動比對到的網址先存起來，改名後才不會不見
        if (card.Url != null && SiteUrl.Read(card.Paths[0]) == null)
        {
            try { SiteUrl.Write(card.Paths[0], card.Url); }
            catch (Exception) { }
        }

        var moves = new List<(int Index, string From, string To)>();
        for (int i = 0; i < card.Paths.Count; i++)
        {
            var from = card.Paths[i];
            if (Path.GetFileName(from) == newName) continue;
            var to = Path.Combine(Path.GetDirectoryName(from)!, newName);
            bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && Path.Exists(to))
                throw new InvalidOperationException($"{Path.GetDirectoryName(from)} 裡已經有「{newName}」了");
            moves.Add((i, from, to));
        }

        var done = new List<(string From, string To)>();
        try
        {
            foreach (var (_, from, to) in moves)
            {
                MoveFile(from, to);
                done.Add((from, to));
            }
        }
        catch
        {
            foreach (var (from, to) in Enumerable.Reverse(done))
                try { MoveFile(to, from); } catch (Exception) { }
            throw;
        }

        foreach (var (i, _, to) in moves) card.Paths[i] = to;
        card.SetFileName(newName);
        // 原本沒有網址時，用新檔名再比對一次
        if (card.Url == null) card.Url = LoadUrl(SiteUrl.Read(card.Paths[0]), newName);
    }

    /// <summary>移動檔案；只改大小寫時先移到暫時名稱，避免被當成同一個路徑。</summary>
    private static void MoveFile(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            var tmp = from + ".rename-" + Guid.NewGuid().ToString("N")[..8];
            File.Move(from, tmp);
            File.Move(tmp, to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    /// <summary>修改角色名稱：直接改寫卡片檔案內容，所有硬連結會一起更新。</summary>
    public void RenameChara(Card card, string lastName, string firstName)
    {
        var path = card.Paths[0];
        FileUtil.WithWritable(path, () => CharaCardEditor.Write(path, lastName.Trim(), firstName.Trim()));
        card.GameName = CardReader.Read(path).Name ?? "";
        card.RefreshFileInfo();
    }

    /// <summary>
    /// KK 卡和 Koikatsu Sunshine 卡互相轉換：直接改寫卡片檔案，所有硬連結會一起更新，
    /// 匯入時間（檔案建立時間）不變。來回轉換會得到和原本完全相同的檔案。
    /// </summary>
    public void ConvertGame(Card card, bool toSunshine)
    {
        var path = card.Paths[0];
        FileUtil.WithWritable(path, () => CharaCardEditor.ConvertGame(path, toSunshine));
        var info = CardReader.Read(path);
        card.GameName = info.Name ?? "";
        card.IsSunshine = info.IsSunshine;
        card.RefreshFileInfo();
    }

    /// <summary>重排卡片的服裝順序，order[新位置] = 原本的服裝編號。</summary>
    public void ReorderOutfits(Card card, IReadOnlyList<int> order)
    {
        var path = card.Paths[0];
        FileUtil.WithWritable(path, () => OutfitReorder.ApplyToFile(path, order));
        card.RefreshFileInfo();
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
