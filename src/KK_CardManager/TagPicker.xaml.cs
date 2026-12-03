using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace KK_CardManager;

/// <summary>某一個 tag 類別的下拉選單：可搜尋、選擇項目、新增項目、清除。</summary>
public partial class TagPicker : UserControl
{
    private sealed record Entry(string Value, string Text, bool Favorite)
    {
        public override string ToString() => Favorite ? "★ " + Text : Text;
    }

    private List<Entry> _items = [];

    /// <summary>選了項目（null 代表清除）。</summary>
    public event Action<TagPicker, string?>? Chosen;

    public string Category { get; }

    public TagPicker(string category)
    {
        InitializeComponent();
        Category = category;
        CaptionText.Text = category;
    }

    /// <summary>設定項目清單，最愛項目排在最前面並加上 ★。</summary>
    public void SetItems(IEnumerable<string> items, Func<string, bool>? isFavorite = null)
    {
        _items = items.Select(i => new Entry(i, Display(i), isFavorite?.Invoke(i) ?? false))
            .OrderByDescending(e => e.Favorite)
            .ToList();
        ApplyFilter();
    }

    /// <summary>顯示目前選取卡片的值。</summary>
    public void SetValue(string? value) => ValueText.Text = value ?? "";

    private static string Display(string item) => item.Replace('\\', '/');

    private void Pop_Opened(object? sender, EventArgs e)
    {
        FilterBox.Text = "";
        ApplyFilter();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FilterBox.Focus());
    }

    private void ApplyFilter()
    {
        var f = FilterBox.Text.Trim();
        var shown = _items
            .Where(i => f.Length == 0 || i.Text.Contains(f, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        List.ItemsSource = shown;
        if (shown.Count > 0) List.SelectedIndex = 0;

        bool exact = shown.Any(i => string.Equals(i.Text, f.Replace('\\', '/'), StringComparison.CurrentCultureIgnoreCase));
        AddButton.Visibility = f.Length > 0 && !exact ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Content = $"新增「{f}」";
    }

    private void Choose(string? item)
    {
        Toggle.IsChecked = false;
        Chosen?.Invoke(this, item);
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
                // 有完全相同或篩選後的項目就選它，否則新增
                if (AddButton.Visibility == Visibility.Visible && List.Items.Count == 0)
                    Choose(FilterBox.Text.Trim());
                else if (List.SelectedItem is Entry s)
                    Choose(s.Value);
                e.Handled = true;
                break;
            case Key.Escape:
                Toggle.IsChecked = false;
                e.Handled = true;
                break;
        }
    }

    private void List_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Entry s }) Choose(s.Value);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && List.SelectedItem is Entry s) Choose(s.Value);
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => Choose(FilterBox.Text.Trim());

    private void ClearButton_Click(object sender, RoutedEventArgs e) => Choose(null);
}
