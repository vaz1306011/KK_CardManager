using System.Collections.ObjectModel;
using System.ComponentModel;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>左側篩選樹的節點。</summary>
public sealed class FilterNode : INotifyPropertyChanged
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required Func<Card, bool> Match { get; init; }
    public ObservableCollection<FilterNode> Children { get; } = [];

    /// <summary>項目節點才有：所屬類別與項目路徑。</summary>
    public CategoryConfig? Category { get; init; }
    public string? Item { get; init; }

    /// <summary>只畫一條分隔線的節點，不能選取；搜尋時因為沒有名稱會自動藏起來。</summary>
    public bool IsSeparator { get; init; }

    /// <summary>計數用的 key，預設同 <see cref="Key"/>；最愛項目底下的捷徑節點沿用原項目的計數。</summary>
    public string? CountKey { get; init; }

    private int _count;
    public int Count
    {
        get => _count;
        set { _count = value; OnPropertyChanged(nameof(Display)); }
    }

    public string Display => $"{Label}  ({Count})";

    /// <summary>名稱前面掛一顆星（最愛卡片、最愛項目、被加入最愛的項目），畫在文字左邊不佔位置，名稱才會跟其他節點對齊。</summary>
    private bool _isStarred;
    public bool IsStarred
    {
        get => _isStarred;
        set { if (_isStarred != value) { _isStarred = value; OnPropertyChanged(nameof(IsStarred)); } }
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
    }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; OnPropertyChanged(nameof(IsExpanded)); }
    }

    /// <summary>tag 樹搜尋時，不符合的節點會被藏起來。</summary>
    private bool _isVisible = true;
    public bool IsVisible
    {
        get => _isVisible;
        set { _isVisible = value; OnPropertyChanged(nameof(IsVisible)); }
    }

    /// <summary>拖曳卡片經過、放開後會加進這個節點時標示出來。</summary>
    private bool _isDropTarget;
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { _isDropTarget = value; OnPropertyChanged(nameof(IsDropTarget)); }
    }

    public IEnumerable<FilterNode> SelfAndDescendants() =>
        Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>依目前的類別與項目建立整棵樹。項目節點包含底下子資料夾的卡片。</summary>
    public static List<FilterNode> Build(Library lib)
    {
        var roots = new List<FilterNode>
        {
            new() { Key = "all", Label = "全部", Match = _ => true },
        };
        roots.Add(new() { Key = "test", Label = "新的卡片", Match = c => c.InTest });
        if (lib.FavoriteDir != null)
        {
            roots.Add(new() { Key = "fav", Label = "最愛卡片", Match = c => c.IsFavorite, IsStarred = true });
            var favItems = new FilterNode { Key = "favitem", Label = "最愛項目", Match = lib.HasFavoriteItem, IsStarred = true };
            foreach (var n in FavoriteItemNodes(lib)) favItems.Children.Add(n);
            roots.Add(favItems);
            roots.Add(new() { Key = "sep:fav", Label = "", Match = _ => false, IsSeparator = true });
        }

        roots.Add(new() { Key = "untagged", Label = "沒有任何 tag", Match = c => !c.HasAnyTag });

        foreach (var cat in lib.Categories)
        {
            var name = cat.Name;
            var catNode = new FilterNode { Key = "cat:" + name, Label = name, Match = c => c.TagsOf(name).Count > 0 };
            catNode.Children.Add(new FilterNode { Key = $"none:{name}", Label = "（未設定）", Match = c => c.TagsOf(name).Count == 0 });

            var byPath = new Dictionary<string, FilterNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in lib.Items[name])
            {
                var node = ItemNode(lib, cat, it);
                byPath[it] = node;
                var sep = it.LastIndexOf('\\');
                var parent = sep < 0 ? null : byPath.GetValueOrDefault(it[..sep]);
                (parent ?? catNode).Children.Add(node);
            }
            roots.Add(catNode);
        }
        return roots;
    }

    /// <summary>「最愛項目」底下的每個最愛項目（例如最愛作者），點了只看那一個。</summary>
    private static List<FilterNode> FavoriteItemNodes(Library lib)
    {
        var favs = lib.Categories
            .SelectMany(cat => lib.Items[cat.Name].Where(i => lib.IsFavoriteItem(cat.Name, i)).Select(i => (cat, i)))
            .ToList();
        bool multiCat = favs.Select(f => f.cat).Distinct().Count() > 1;
        return favs.Select(f =>
        {
            var (cat, it) = f;
            var name = cat.Name;
            var prefix = it + "\\";
            return new FilterNode
            {
                Key = $"favitem:{name}:{it}",
                CountKey = $"item:{name}:{it}",
                Label = (multiCat ? name + "：" : "") + it.Replace('\\', '/'),
                Category = cat,
                Item = it,
                Match = c => c.TagsOf(name).Any(t =>
                    t.Equals(it, StringComparison.OrdinalIgnoreCase) || t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
            };
        }).ToList();
    }

    /// <summary>
    /// 最愛項目有變時只更新「最愛項目」底下的節點，不整棵重建（重建會捲回最上面，項目多時也會卡一下）。
    /// 已經在的節點保留原本的物件，傳回新加入的節點；找不到「最愛項目」時傳回 null。
    /// </summary>
    public static List<FilterNode>? UpdateFavoriteItems(List<FilterNode> roots, Library lib)
    {
        if (roots.FirstOrDefault(r => r.Key == "favitem") is not { } favItems) return null;
        // 類別底下的項目節點跟著更新前面的星星
        foreach (var n in roots.Where(r => r.Key.StartsWith("cat:")).SelectMany(r => r.SelfAndDescendants()))
            if (n.Category != null && n.Item != null) n.IsStarred = lib.IsFavoriteItem(n.Category.Name, n.Item);
        var fresh = FavoriteItemNodes(lib);
        var keep = favItems.Children.ToDictionary(n => n.Key, StringComparer.OrdinalIgnoreCase);
        var added = new List<FilterNode>();
        // 分類數從一個變多個（或反過來）時名稱前綴會變，這種情況整批換掉
        bool sameLabels = fresh.All(n => !keep.TryGetValue(n.Key, out var old) || old.Label == n.Label);
        for (int i = favItems.Children.Count - 1; i >= 0; i--)
            if (!sameLabels || !fresh.Any(n => n.Key.Equals(favItems.Children[i].Key, StringComparison.OrdinalIgnoreCase)))
                favItems.Children.RemoveAt(i);
        for (int i = 0; i < fresh.Count; i++)
        {
            if (sameLabels && keep.TryGetValue(fresh[i].Key, out var old))
            {
                int from = favItems.Children.IndexOf(old);
                if (from != i) favItems.Children.Move(from, i);
            }
            else
            {
                favItems.Children.Insert(i, fresh[i]);
                added.Add(fresh[i]);
            }
        }
        return added;
    }

    private static FilterNode ItemNode(Library lib, CategoryConfig cat, string it)
    {
        var name = cat.Name;
        var prefix = it + "\\";
        var sep = it.LastIndexOf('\\');
        return new FilterNode
        {
            Key = $"item:{name}:{it}",
            Label = sep < 0 ? it : it[(sep + 1)..],
            Category = cat,
            Item = it,
            IsStarred = lib.IsFavoriteItem(name, it),
            Match = c => c.TagsOf(name).Any(t =>
                t.Equals(it, StringComparison.OrdinalIgnoreCase) || t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
        };
    }

    /// <summary>
    /// 把類別裡樹上還沒有的項目加進去（依項目清單的順序插到對應位置），傳回加進去的節點。
    /// 只加不刪，用在新增項目時，不必整棵樹重建。找不到類別節點時傳回 null。
    /// </summary>
    public static List<FilterNode>? AddMissingItems(List<FilterNode> roots, Library lib, CategoryConfig cat)
    {
        if (roots.FirstOrDefault(r => r.Key == "cat:" + cat.Name) is not { } catNode) return null;
        var byPath = catNode.SelfAndDescendants().Where(n => n.Item != null)
            .ToDictionary(n => n.Item!, StringComparer.OrdinalIgnoreCase);
        var added = new List<FilterNode>();
        // 項目清單已排序，上層一定比底下的先出現
        foreach (var it in lib.Items[cat.Name])
        {
            if (byPath.ContainsKey(it)) continue;
            var node = ItemNode(lib, cat, it);
            byPath[it] = node;
            var sep = it.LastIndexOf('\\');
            var parent = sep < 0 ? catNode : byPath.GetValueOrDefault(it[..sep]) ?? catNode;
            // 插在第一個排在它後面的項目前面（類別底下的「（未設定）」沒有 Item，固定在最前面）
            int index = parent.Children.Count;
            for (int i = 0; i < parent.Children.Count; i++)
            {
                if (parent.Children[i].Item is { } other
                    && StringComparer.CurrentCultureIgnoreCase.Compare(other, it) > 0)
                {
                    index = i;
                    break;
                }
            }
            parent.Children.Insert(index, node);
            added.Add(node);
        }
        return added;
    }

    /// <summary>
    /// 依排序方式重新排列各層的項目節點（沒有 Item 的節點，例如「（未設定）」，固定在最前面）。
    /// 用 Move 調整位置，不會重建節點，選取和展開狀態都保留。
    /// </summary>
    public static void Sort(IEnumerable<FilterNode> roots, TreeSortMode mode)
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        foreach (var n in roots.SelectMany(r => r.SelfAndDescendants()))
        {
            var kids = n.Children;
            if (kids.Count < 2) continue;
            var fixedNodes = kids.Where(c => c.Item == null);
            var items = kids.Where(c => c.Item != null);
            var sorted = mode == TreeSortMode.Count
                ? items.OrderByDescending(c => c.Count).ThenBy(c => c.Label, byName)
                : items.OrderBy(c => c.Label, byName);
            var order = fixedNodes.Concat(sorted).ToList();
            for (int i = 0; i < order.Count; i++)
            {
                int from = kids.IndexOf(order[i]);
                if (from != i) kids.Move(from, i);
            }
        }
    }

    /// <summary>重新計算每個節點的卡片數。</summary>
    public static void UpdateCounts(IEnumerable<FilterNode> roots, Library lib, IReadOnlyCollection<Card> cards)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Inc(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

        foreach (var c in cards)
        {
            Inc("all");
            if (!c.HasAnyTag) Inc("untagged");
            if (c.IsFavorite) Inc("fav");
            if (c.InTest) Inc("test");
            if (lib.HasFavoriteItem(c)) Inc("favitem");
            foreach (var cat in lib.Categories)
            {
                var tags = c.TagsOf(cat.Name);
                if (tags.Count == 0) { Inc($"none:{cat.Name}"); continue; }
                Inc("cat:" + cat.Name);
                // 每個項目和它的上層都算一次（同一張卡不重複計算）
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in tags)
                {
                    var parts = t.Split('\\');
                    for (int i = 1; i <= parts.Length; i++)
                        keys.Add(string.Join('\\', parts[..i]));
                }
                foreach (var k in keys) Inc($"item:{cat.Name}:{k}");
            }
        }

        foreach (var n in roots.SelectMany(r => r.SelfAndDescendants()))
            n.Count = counts.TryGetValue(n.CountKey ?? n.Key, out var v) ? v : 0;
    }
}
