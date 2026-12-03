using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 編輯 tag 視窗：上方列出選取卡片目前的 tag，可以拿掉；下方綜合所有分類搜尋，勾選既有項目，
/// 或輸入新名稱再選要新增到哪個分類，最後一起套用。
/// 一張卡在同一個分類只能有一個項目，所以每個分類最多一個。要變更的部分放在 <see cref="Result"/>。
/// </summary>
public partial class TagSearchWindow : Window
{
    /// <param name="isMixed">選取的卡在這個分類的項目不一樣，代表「維持原狀」。</param>
    public sealed class Entry(CategoryConfig config, string value, bool favorite, bool isNew = false, bool isMixed = false)
        : INotifyPropertyChanged
    {
        public CategoryConfig Config { get; } = config;
        public string Value { get; } = value;
        public bool Favorite { get; } = favorite;
        public bool IsMixed { get; } = isMixed;
        public string Category => Config.Name;
        public string Name => IsMixed ? "（多個）" : Value.Replace('\\', '/') + (isNew ? "（新增）" : "");
        public string Display => (Favorite ? "★ " : "") + Name;

        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly IReadOnlyList<CategoryConfig> _categories;
    private readonly List<Entry> _items;

    /// <summary>開啟時各分類已有的 tag（多張卡不同時是 IsMixed 的項目）。</summary>
    private readonly Dictionary<CategoryConfig, Entry> _initial = [];

    /// <summary>要變更的分類與項目，null 代表清除。</summary>
    public IReadOnlyList<(CategoryConfig Category, string? Item)> Result { get; private set; } = [];

    public TagSearchWindow(Library lib, IReadOnlyList<Card> cards)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _categories = lib.Categories;
        // 最愛項目排最前面，其餘依分類順序
        _items = lib.Categories
            .SelectMany(c => lib.Items[c.Name].Select(i => new Entry(c, i, lib.IsFavoriteItem(c.Name, i))))
            .OrderByDescending(e => e.Favorite)
            .ToList();
        LoadCurrentTags(cards);
        ApplyFilter();
        UpdateChecked();
        Loaded += (_, _) => FilterBox.Focus();
    }

    /// <summary>把選取卡片目前的 tag 預先勾選：每張卡都同一個項目就勾它，不一樣就顯示「（多個）」。</summary>
    private void LoadCurrentTags(IReadOnlyList<Card> cards)
    {
        foreach (var cat in _categories)
        {
            var tags = cards.Select(c => c.TagsOf(cat.Name)).ToList();
            if (tags.All(t => t.Count == 0)) continue;

            Entry entry;
            if (tags.All(t => t.Count == 1) && tags.Select(t => t[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            {
                var value = tags[0][0];
                entry = _items.FirstOrDefault(i => i.Config == cat && string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase))
                        ?? new Entry(cat, value, false);
                if (!_items.Contains(entry)) _items.Add(entry);
            }
            else entry = new Entry(cat, "", false, isMixed: true);

            entry.IsChecked = true;
            _initial[cat] = entry;
        }
    }

    private string FilterText => FilterBox.Text.Trim();

    private void ApplyFilter()
    {
        var f = FilterText.Replace('\\', '/');
        var shown = _items
            .Where(i => f.Length == 0 || i.Value.Replace('\\', '/').Contains(f, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        List.ItemsSource = shown;
        if (shown.Count > 0) List.SelectedIndex = 0;

        bool exact = shown.Any(i => string.Equals(i.Value.Replace('\\', '/'), f, StringComparison.CurrentCultureIgnoreCase));
        AddButton.Visibility = f.Length > 0 && !exact ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Content = $"新增「{FilterText}」…";
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>切換勾選；勾選時取消同分類的其他項目。</summary>
    private void Toggle(Entry entry)
    {
        bool check = !entry.IsChecked;
        if (check)
            foreach (var other in AllEntries.Where(i => i.IsChecked && i.Config == entry.Config))
                other.IsChecked = false;
        entry.IsChecked = check;
        UpdateChecked();
    }

    /// <summary>清單裡的項目加上「（多個）」。</summary>
    private IEnumerable<Entry> AllEntries => _items.Concat(_initial.Values.Where(i => i.IsMixed));

    private List<Entry> Checked => _categories
        .SelectMany(c => AllEntries.Where(i => i.IsChecked && i.Config == c))
        .ToList();

    private void UpdateChecked()
    {
        var list = Checked;
        CheckedBar.ItemsSource = list;
        CheckedHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CheckedChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Entry s }) Toggle(s);
        FilterBox.Focus();
    }

    /// <summary>把目前反白的項目加到上面並清空搜尋，方便接著找下一個。</summary>
    private void CheckHighlighted()
    {
        if (List.SelectedItem is not Entry s) return;
        if (!s.IsChecked) Toggle(s);
        FilterBox.Clear();
    }

    /// <summary>問要新增到哪個分類（只有一個分類時直接用它），加進清單並勾選。</summary>
    private bool AddNew()
    {
        var name = FilterText;
        if (name.Length == 0 || _categories.Count == 0) return false;
        int index = _categories.Count == 1
            ? 0
            : Dialog.Choose(this, $"要把「{name}」新增到哪個分類？", Title, _categories.Select(c => c.Name).ToList());
        if (index < 0) return false;

        var entry = new Entry(_categories[index], name, false, isNew: true);
        _items.Insert(0, entry);
        Toggle(entry);
        FilterBox.Clear();
        FilterBox.Focus();
        return true;
    }

    /// <summary>把搜尋結果加到上面：有反白的項目就加它，沒有就新增。沒加成時傳回 false。</summary>
    private bool AddSearchResult()
    {
        if (List.SelectedItem is Entry)
        {
            CheckHighlighted();
            return true;
        }
        return AddButton.Visibility == Visibility.Visible && AddNew();
    }

    /// <summary>跟開啟時比較，只把有變的分類放進結果。</summary>
    private void Apply()
    {
        var result = new List<(CategoryConfig, string?)>();
        foreach (var cat in _categories)
        {
            var now = AllEntries.FirstOrDefault(i => i.IsChecked && i.Config == cat);
            var before = _initial.GetValueOrDefault(cat);
            if (now == before) continue;
            if (now == null) result.Add((cat, null));
            else if (!now.IsMixed) result.Add((cat, now.Value));
        }
        Result = result;
        DialogResult = true;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when List.Items.Count > 0:
                List.SelectedIndex = Math.Min(List.SelectedIndex + 1, List.Items.Count - 1);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when List.Items.Count > 0:
                List.SelectedIndex = Math.Max(List.SelectedIndex - 1, 0);
                List.ScrollIntoView(List.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                // 有搜尋文字就先加到上面，再直接套用
                if (FilterText.Length == 0 || AddSearchResult()) Apply();
                e.Handled = true;
                break;
            case Key.Tab when FilterText.Length > 0 && Keyboard.Modifiers == ModifierKeys.None:
                // 加到上面並清空搜尋，接著輸入下一個；空白時維持一般的 Tab 切換焦點
                AddSearchResult();
                e.Handled = true;
                break;
        }
    }

    private void List_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Entry s }) Toggle(s);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && List.SelectedItem is Entry s)
        {
            Toggle(s);
            e.Handled = true;
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddNew();

    private void OkButton_Click(object sender, RoutedEventArgs e) => Apply();
}
