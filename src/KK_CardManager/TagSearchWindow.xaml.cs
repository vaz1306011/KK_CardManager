using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 編輯 tag 視窗：上方列出選取卡片目前的 tag，可以拿掉；下方綜合所有分類搜尋，勾選既有項目，
/// 或輸入新名稱再選要新增到哪個分類，最後一起套用。同一個分類可以有多個項目。
/// 選取的卡只有部分有的項目顯示為方塊，不動它就維持原狀。要變更的部分放在 <see cref="Result"/>。
/// </summary>
public partial class TagSearchWindow : Window
{
    public sealed class Entry(CategoryConfig config, string value, bool favorite, bool isNew = false)
        : INotifyPropertyChanged
    {
        public CategoryConfig Config { get; } = config;
        public string Value { get; } = value;
        public bool Favorite { get; } = favorite;
        public string Category => Config.Name;

        /// <summary>開啟時的狀態：true 全部有、null 部分有、false 都沒有。</summary>
        public bool? Initial { get; set; } = false;

        public string Name => Value.Replace('\\', '/') + (isNew ? "（新增）" : "") + (IsChecked == null ? "（部分）" : "");
        public string Display => (Favorite ? "★ " : "") + Name;

        private bool? _isChecked = false;
        public bool? IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly IReadOnlyList<CategoryConfig> _categories;
    private readonly List<Entry> _items;

    /// <summary>要變更的分類與項目：Add 為 true 是加到所有卡，false 是從所有卡拿掉。</summary>
    public IReadOnlyList<(CategoryConfig Category, string Item, bool Add)> Result { get; private set; } = [];

    /// <summary>按了套用（不是取消或直接關掉）。</summary>
    public bool Applied { get; private set; }

    /// <summary>正在問要新增到哪個分類，避免重複開出選擇視窗。</summary>
    private bool _choosing;

    public TagSearchWindow(Library lib, IReadOnlyList<Card> cards)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        Title = Card.WindowTitle("編輯 tag", cards);
        _categories = lib.Categories;
        _items = lib.Categories
            .SelectMany(c => lib.Items[c.Name].Select(i => new Entry(c, i, lib.IsFavoriteItem(c.Name, i))))
            .ToList();
        LoadCurrentTags(cards);
        // 已經有的 tag 排最上面（依分類順序），接著是最愛項目，其餘依分類順序
        _items = _items
            .OrderByDescending(e => e.Initial != false)
            .ThenByDescending(e => e.Favorite)
            .ToList();
        ApplyFilter();
        UpdateChecked();
        Loaded += (_, _) => FilterBox.Focus();
    }

    /// <summary>把選取卡片目前的 tag 預先勾選：每張卡都有就勾，只有部分有就顯示方塊。</summary>
    private void LoadCurrentTags(IReadOnlyList<Card> cards)
    {
        foreach (var cat in _categories)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cards)
            foreach (var t in c.TagsOf(cat.Name).Distinct(StringComparer.OrdinalIgnoreCase))
                counts[t] = counts.GetValueOrDefault(t) + 1;

            foreach (var (value, n) in counts)
            {
                var entry = _items.FirstOrDefault(i => i.Config == cat && string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
                if (entry == null) _items.Add(entry = new Entry(cat, value, false));
                entry.Initial = n >= cards.Count ? true : null;
                entry.IsChecked = entry.Initial;
            }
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

    /// <summary>切換勾選。原本部分有的項目依序切換：全部加上 → 全部拿掉 → 維持原狀。</summary>
    private void Toggle(Entry entry)
    {
        entry.IsChecked = entry.IsChecked switch
        {
            true => false,
            false when entry.Initial == null => null,
            _ => true,
        };
        UpdateChecked();
    }

    private List<Entry> Checked => _categories
        .SelectMany(c => _items.Where(i => i.IsChecked != false && i.Config == c))
        .ToList();

    private void UpdateChecked()
    {
        var list = Checked;
        CheckedBar.ItemsSource = list;
        CheckedHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CheckedChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Entry s })
        {
            s.IsChecked = false;
            UpdateChecked();
        }
        FilterBox.Focus();
    }

    /// <summary>把目前反白的項目加到上面並清空搜尋，方便接著找下一個。</summary>
    private void CheckHighlighted()
    {
        if (List.SelectedItem is not Entry s) return;
        if (s.IsChecked != true)
        {
            s.IsChecked = true;
            UpdateChecked();
        }
        FilterBox.Clear();
    }

    /// <summary>問要新增到哪個分類（只有一個分類時直接用它），加進清單並勾選。</summary>
    private async Task<bool> AddNewAsync()
    {
        var name = FilterText;
        if (name.Length == 0 || _categories.Count == 0 || _choosing) return false;
        int index = 0;
        if (_categories.Count > 1)
        {
            _choosing = true;
            try
            {
                index = await Dialog.ChooseAsync(this, $"要把「{name}」新增到哪個分類？", Title,
                    _categories.Select(c => c.Name).ToList());
            }
            finally
            {
                _choosing = false;
            }
        }
        // 選擇時這個視窗可能已經關掉了
        if (index < 0 || !IsLoaded) return false;

        var entry = new Entry(_categories[index], name, false, isNew: true);
        _items.Insert(0, entry);
        Toggle(entry);
        FilterBox.Clear();
        FilterBox.Focus();
        return true;
    }

    /// <summary>把搜尋結果加到上面：有反白的項目就加它，沒有就新增。沒加成時傳回 false。</summary>
    private async Task<bool> AddSearchResultAsync()
    {
        if (List.SelectedItem is Entry)
        {
            CheckHighlighted();
            return true;
        }
        return AddButton.Visibility == Visibility.Visible && await AddNewAsync();
    }

    /// <summary>跟開啟時比較，只把有變的項目放進結果。</summary>
    private void Apply()
    {
        Result = _items
            .Where(i => i.IsChecked != null && i.IsChecked != i.Initial)
            .Select(i => (i.Config, i.Value, i.IsChecked == true))
            .ToList();
        Applied = true;
        Close();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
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
                e.Handled = true;
                if (FilterText.Length == 0 || await AddSearchResultAsync()) Apply();
                break;
            case Key.Tab when FilterText.Length > 0 && Keyboard.Modifiers == ModifierKeys.None:
                // 加到上面並清空搜尋，接著輸入下一個；空白時維持一般的 Tab 切換焦點
                e.Handled = true;
                await AddSearchResultAsync();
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

    private async void AddButton_Click(object sender, RoutedEventArgs e) => await AddNewAsync();

    private void OkButton_Click(object sender, RoutedEventArgs e) => Apply();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();
}
