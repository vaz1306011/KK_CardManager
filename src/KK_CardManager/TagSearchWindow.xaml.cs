using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 綜合所有分類的 tag 搜尋視窗：選既有項目，或輸入新名稱再選要新增到哪個分類。
/// 結果放在 <see cref="ResultCategory"/> / <see cref="ResultItem"/>。
/// </summary>
public partial class TagSearchWindow : Window
{
    public sealed record Entry(CategoryConfig Config, string Value, bool Favorite)
    {
        public string Category => Config.Name;
        public string Display => (Favorite ? "★ " : "") + Value.Replace('\\', '/');
    }

    private readonly IReadOnlyList<CategoryConfig> _categories;
    private readonly List<Entry> _items;

    public CategoryConfig? ResultCategory { get; private set; }
    public string? ResultItem { get; private set; }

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
        Loaded += (_, _) => FilterBox.Focus();
    }

    private string FilterText => FilterBox.Text.Trim();

    private void ApplyFilter()
    {
        var f = FilterText;
        var shown = _items
            .Where(i => f.Length == 0 || i.Value.Replace('\\', '/').Contains(f, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        List.ItemsSource = shown;
        if (shown.Count > 0) List.SelectedIndex = 0;

        bool exact = shown.Any(i => string.Equals(i.Value.Replace('\\', '/'), f.Replace('\\', '/'), StringComparison.CurrentCultureIgnoreCase));
        AddButton.Visibility = f.Length > 0 && !exact ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Content = $"新增「{f}」…";
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Choose(CategoryConfig cat, string item)
    {
        ResultCategory = cat;
        ResultItem = item;
        DialogResult = true;
    }

    /// <summary>問要新增到哪個分類；只有一個分類時直接用它。</summary>
    private void AddNew()
    {
        var name = FilterText;
        if (name.Length == 0 || _categories.Count == 0) return;
        int index = _categories.Count == 1
            ? 0
            : Dialog.Choose(this, $"要把「{name}」新增到哪個分類？", Title, _categories.Select(c => c.Name).ToList());
        if (index >= 0) Choose(_categories[index], name);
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
                // 有篩選後的項目就選它，否則新增
                if (List.SelectedItem is Entry s) Choose(s.Config, s.Value);
                else if (AddButton.Visibility == Visibility.Visible) AddNew();
                e.Handled = true;
                break;
            case Key.Escape:
                DialogResult = false;
                e.Handled = true;
                break;
        }
    }

    private void List_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Entry s }) Choose(s.Config, s.Value);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && List.SelectedItem is Entry s) Choose(s.Config, s.Value);
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddNew();
}
