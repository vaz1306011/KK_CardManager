using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KK_CardManager;

/// <summary>某一個 tag 類別的下拉選單：可搜尋、選擇項目、新增項目、清除。</summary>
public partial class TagPicker : UserControl
{
    /// <param name="Value">項目名稱；null 是第一個「（無）」，代表清除這一類的 tag。</param>
    private sealed record Entry(string? Value, string Text, bool Favorite)
    {
        public static readonly Entry None = new(null, "（無）", false);

        public override string ToString() => Favorite ? "★ " + Text : Text;
    }

    private List<Entry> _items = [];

    /// <summary>選了項目（null 代表清除）。</summary>
    public event Action<TagPicker, string?>? Chosen;

    public string Category { get; }

    /// <summary>下拉面板要放進去的疊加層（主視窗最上層的 Canvas）。</summary>
    private readonly Canvas _overlay;

    public TagPicker(string category, Canvas overlay)
    {
        InitializeComponent();
        Category = category;
        CaptionText.Text = category;
        _overlay = overlay;
        ((Grid)Content).Children.Remove(DropPanel);
        DropPanel.IsKeyboardFocusWithinChanged += DropPanel_IsKeyboardFocusWithinChanged;
        Unloaded += (_, _) => Toggle.IsChecked = false;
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

    #region 下拉面板開關

    private Window? _window;

    private void Toggle_Checked(object sender, RoutedEventArgs e)
    {
        if (_overlay.Parent is not Visual root || !root.IsAncestorOf(Toggle))
        {
            Toggle.IsChecked = false;
            return;
        }
        // 放在按鈕正下方，超出視窗右緣時往左移
        var pos = Toggle.TransformToVisual(_overlay).Transform(new Point(0, Toggle.ActualHeight));
        Canvas.SetLeft(DropPanel, Math.Max(0, Math.Min(pos.X, _overlay.ActualWidth - DropPanel.Width)));
        Canvas.SetTop(DropPanel, pos.Y);
        _overlay.Children.Add(DropPanel);

        _window = Window.GetWindow(this);
        if (_window != null)
        {
            _window.PreviewMouseDown += Window_PreviewMouseDown;
            _window.Deactivated += Window_Deactivated;
        }

        FilterBox.Text = "";
        ApplyFilter();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FilterBox.Focus());
    }

    private void Toggle_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_window != null)
        {
            _window.PreviewMouseDown -= Window_PreviewMouseDown;
            _window.Deactivated -= Window_Deactivated;
            _window = null;
        }
        // 焦點在面板裡時先移回按鈕，避免拿掉面板後焦點不見
        if (DropPanel.IsKeyboardFocusWithin) Toggle.Focus();
        _overlay.Children.Remove(DropPanel);
    }

    /// <summary>點面板和按鈕以外的地方就關閉（按鈕自己會切換開關）。</summary>
    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!DropPanel.IsMouseOver && !Toggle.IsMouseOver) Toggle.IsChecked = false;
    }

    private void Window_Deactivated(object? sender, EventArgs e) => Toggle.IsChecked = false;

    /// <summary>焦點移到面板外（例如 Ctrl+F、Tab）就關閉。</summary>
    private void DropPanel_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not false) return;
        // 等焦點真的移過去再判斷，點按鈕本身時交給按鈕切換
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!DropPanel.IsKeyboardFocusWithin && !Toggle.IsKeyboardFocusWithin) Toggle.IsChecked = false;
        });
    }

    #endregion

    private void ApplyFilter()
    {
        var f = FilterBox.Text.Trim();
        // 沒有搜尋時第一個放「（無）」，但預設反白下一個，避免直接按 Enter 就清掉 tag
        var shown = (f.Length == 0 ? [Entry.None] : Enumerable.Empty<Entry>())
            .Concat(_items.Where(i => f.Length == 0 || i.Text.Contains(f, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        List.ItemsSource = shown;
        if (shown.Count > 0) List.SelectedIndex = shown[0] == Entry.None && shown.Count > 1 ? 1 : 0;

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
}
