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

    /// <summary>計數用的 key，預設同 <see cref="Key"/>；最愛項目底下的捷徑節點沿用原項目的計數。</summary>
    public string? CountKey { get; init; }

    private int _count;
    public int Count
    {
        get => _count;
        set { _count = value; OnPropertyChanged(nameof(Display)); }
    }

    public string Display => $"{Label}  ({Count})";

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
            new() { Key = "untagged", Label = "沒有任何 tag", Match = c => !c.HasAnyTag },
        };
        roots.Add(new() { Key = "test", Label = $"在 {lib.Section.InboxFolder} 裡", Match = c => c.InTest });
        if (lib.FavoriteDir != null)
        {
            roots.Add(new() { Key = "fav", Label = "★ 最愛卡片", Match = c => c.IsFavorite });
            var favItems = new FilterNode { Key = "favitem", Label = "★ 最愛項目", Match = lib.HasFavoriteItem };
            // 底下列出每個最愛項目（例如最愛作者），點了只看那一個
            var favs = lib.Categories
                .SelectMany(cat => lib.Items[cat.Name].Where(i => lib.IsFavoriteItem(cat.Name, i)).Select(i => (cat, i)))
                .ToList();
            bool multiCat = favs.Select(f => f.cat).Distinct().Count() > 1;
            foreach (var (cat, it) in favs)
            {
                var name = cat.Name;
                var prefix = it + "\\";
                favItems.Children.Add(new FilterNode
                {
                    Key = $"favitem:{name}:{it}",
                    CountKey = $"item:{name}:{it}",
                    Label = (multiCat ? name + "：" : "") + it.Replace('\\', '/'),
                    Category = cat,
                    Item = it,
                    Match = c => c.TagsOf(name).Any(t =>
                        t.Equals(it, StringComparison.OrdinalIgnoreCase) || t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
                });
            }
            roots.Add(favItems);
        }

        foreach (var cat in lib.Categories)
        {
            var name = cat.Name;
            var catNode = new FilterNode { Key = "cat:" + name, Label = name, Match = c => c.TagsOf(name).Count > 0 };
            catNode.Children.Add(new FilterNode { Key = $"none:{name}", Label = "（未設定）", Match = c => c.TagsOf(name).Count == 0 });

            var byPath = new Dictionary<string, FilterNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in lib.Items[name])
            {
                var it = item;
                var prefix = it + "\\";
                var sep = it.LastIndexOf('\\');
                var label = sep < 0 ? it : it[(sep + 1)..];
                var node = new FilterNode
                {
                    Key = $"item:{name}:{it}",
                    Label = label,
                    Category = cat,
                    Item = it,
                    Match = c => c.TagsOf(name).Any(t =>
                        t.Equals(it, StringComparison.OrdinalIgnoreCase) || t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
                };
                byPath[it] = node;
                var parent = sep < 0 ? null : byPath.GetValueOrDefault(it[..sep]);
                (parent ?? catNode).Children.Add(node);
            }
            roots.Add(catNode);
        }
        return roots;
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
