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

    private int _count;
    public int Count
    {
        get => _count;
        set { _count = value; OnPropertyChanged(nameof(Display)); }
    }

    public string Display => $"{Label}  ({Count})";

    /// <summary>名稱前面掛一顆星（最愛卡片、被加入最愛的項目），畫在文字左邊不佔位置，名稱才會跟其他節點對齊。</summary>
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

    /// <summary>
    /// 選到某個項目（或「（未設定）」）時，那個類別的欄位如果每張卡都只是重複選到的項目，就不用顯示；
    /// 回傳那個欄位的 key，沒有時回傳 null。有卡片在子項目或同時掛了別的項目時內容不一樣，照常顯示。
    /// </summary>
    public string? RedundantColumn(IEnumerable<Card> cards)
    {
        var category = Category?.Name ?? (Key.StartsWith("none:") ? Key["none:".Length..] : null);
        if (category == null) return null;
        var expected = Item?.Replace('\\', '/') ?? "";
        return cards.Where(Match).All(c => c[category].Equals(expected, StringComparison.OrdinalIgnoreCase))
            ? "cat:" + category
            : null;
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
            roots.Add(new() { Key = "fav", Label = "最愛卡片", Match = c => c.IsFavorite, IsStarred = true });
        if (lib.Section.CardType == CardType.Chara)
            roots.Add(new() { Key = "kks", Label = "KKS 卡片", Match = c => c.IsSunshine });
        if (roots.Count > 2)
            roots.Add(new() { Key = "sep:fav", Label = "", Match = _ => false, IsSeparator = true });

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

    /// <summary>項目加入或移出最愛後更新類別底下項目節點前面的星星（排序時最愛項目會置頂）。</summary>
    public static void UpdateFavoriteMarks(IEnumerable<FilterNode> roots, Library lib)
    {
        foreach (var n in roots.SelectMany(r => r.SelfAndDescendants()))
            if (n.Category != null && n.Item != null) n.IsStarred = lib.IsFavoriteItem(n.Category.Name, n.Item);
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
    /// 依排序方式重新排列各層的項目節點：沒有 Item 的節點（例如「（未設定）」）固定在最前面，接著是置頂的最愛項目，再來是其他項目。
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
            IEnumerable<FilterNode> Sorted(IEnumerable<FilterNode> items) => mode == TreeSortMode.Count
                ? items.OrderByDescending(c => c.Count).ThenBy(c => c.Label, byName)
                : items.OrderBy(c => c.Label, byName);
            var order = fixedNodes
                .Concat(Sorted(kids.Where(c => c.Item != null && c.IsStarred)))
                .Concat(Sorted(kids.Where(c => c.Item != null && !c.IsStarred))).ToList();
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
            if (c.IsSunshine) Inc("kks");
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
            n.Count = counts.TryGetValue(n.Key, out var v) ? v : 0;
    }
}
