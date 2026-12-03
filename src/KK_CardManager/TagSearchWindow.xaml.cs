using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 綜合所有分類的 tag 搜尋視窗：勾選既有項目，或輸入新名稱再選要新增到哪個分類，最後一起套用。
/// 一張卡在同一個分類只能有一個項目，所以每個分類最多勾一個。結果放在 <see cref="Result"/>。
/// </summary>
public partial class TagSearchWindow : Window
{
    public sealed class Entry(CategoryConfig config, string value, bool favorite, bool isNew = false) : INotifyPropertyChanged
    {
        public CategoryConfig Config { get; } = config;
        public string Value { get; } = value;
        public bool Favorite { get; } = favorite;
        public string Category => Config.Name;
        public string Name => Value.Replace('\\', '/') + (isNew ? "（新增）" : "");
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

    /// <summary>要套用的分類與項目，每個分類最多一個。</summary>
    public IReadOnlyList<(CategoryConfig Category, string Item)> Result { get; private set; } = [];

    public TagSearchWindow(Library lib)
    {
        InitializeComponent();
        _categories = lib.Categories;
        // 最愛項目排最前面，其餘依分類順序
        _items = lib.Categories
            .SelectMany(c => lib.Items[c.Name].Select(i => new Entry(c, i, lib.IsFavoriteItem(c.Name, i))))
            .OrderByDescending(e => e.Favorite)
            .ToList();
        ApplyFilter();
        UpdateChecked();
        Loaded += (_, _) => FilterBox.Focus();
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
            foreach (var other in _items.Where(i => i.IsChecked && i.Config == entry.Config))
                other.IsChecked = false;
        entry.IsChecked = check;
        UpdateChecked();
    }

    private List<Entry> Checked => _categories
        .SelectMany(c => _items.Where(i => i.IsChecked && i.Config == c))
        .ToList();

    private void UpdateChecked()
    {
        var list = Checked;
        OkButton.IsEnabled = list.Count > 0;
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
    private void AddNew()
    {
        var name = FilterText;
        if (name.Length == 0 || _categories.Count == 0) return;
        int index = _categories.Count == 1
            ? 0
            : Dialog.Choose(this, $"要把「{name}」新增到哪個分類？", Title, _categories.Select(c => c.Name).ToList());
        if (index < 0) return;

        var entry = new Entry(_categories[index], name, false, isNew: true);
        _items.Insert(0, entry);
        Toggle(entry);
        FilterBox.Clear();
        FilterBox.Focus();
    }

    private void Apply()
    {
        var list = Checked;
        if (list.Count == 0) return;
        Result = list.Select(i => (i.Config, i.Value)).ToList();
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
                // 搜尋框空白：套用；有篩選後的項目：勾選它；都沒有：新增
                if (FilterText.Length == 0) Apply();
                else if (List.SelectedItem is Entry) CheckHighlighted();
                else if (AddButton.Visibility == Visibility.Visible) AddNew();
                e.Handled = true;
                break;
            case Key.Tab when FilterText.Length > 0 && Keyboard.Modifiers == ModifierKeys.None:
                // 有搜尋文字時 Tab 跟 Enter 一樣加到上面；空白時維持一般的 Tab 切換焦點
                if (List.SelectedItem is Entry) CheckHighlighted();
                else if (AddButton.Visibility == Visibility.Visible) AddNew();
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
