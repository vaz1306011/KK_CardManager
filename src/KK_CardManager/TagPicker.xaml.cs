using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KK_CardManager;

/// <summary>
/// 某一個 tag 類別的下拉選單：可搜尋、勾選多個項目、新增項目、清除。
/// 打開時選取卡片已有的項目排在最上面，左邊的勾選框顯示全部有（勾）、部分有（方塊）或沒有。
/// </summary>
public partial class TagPicker : UserControl
{
    /// <param name="value">項目名稱；null 是第一個「（無）」，代表清除這一類的 tag。</param>
    public sealed class Entry(string? value, string text, bool favorite) : INotifyPropertyChanged
    {
        public string? Value { get; } = value;
        public string Text { get; } = text;
        public bool Favorite { get; } = favorite;
        public bool IsNone => Value == null;
        public string Display => Favorite ? "★ " + Text : Text;

        private bool? _isChecked = false;

        /// <summary>true：選取的卡都有；null：部分有；false：都沒有。</summary>
        public bool? IsChecked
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

    private readonly Entry _none = new(null, "（無）", false);
    private List<Entry> _items = [];

    /// <summary>選取的卡各項目有幾張。</summary>
    private Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

    private int _cardCount;

    /// <summary>打開時已經有的、以及這次勾過的項目，排在清單最上面。</summary>
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>勾選（true）或取消（false）某個項目。</summary>
    public event Action<TagPicker, string, bool>? Toggled;

    /// <summary>選了「（無）」，清除這一類的所有項目。</summary>
    public event Action<TagPicker>? Cleared;

    /// <summary>下拉面板打開前（可以在這時設定 <see cref="SetSelection"/>）。</summary>
    public event Action<TagPicker>? Opening;

    /// <summary>下拉面板關閉後。</summary>
    public event Action<TagPicker>? Closed;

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

    public bool IsOpen => Toggle.IsChecked == true;

    /// <summary>設定項目清單，最愛項目排在前面並加上 ★。</summary>
    public void SetItems(IEnumerable<string> items, Func<string, bool>? isFavorite = null)
    {
        _items = items.Select(i => new Entry(i, Display(i), isFavorite?.Invoke(i) ?? false))
            .OrderByDescending(e => e.Favorite)
            .ToList();
        UpdateChecks();
        ApplyFilter();
    }

    /// <summary>設定選取卡片在這一類的項目（每張卡一個清單），更新按鈕上的文字和勾選狀態。</summary>
    public void SetSelection(IReadOnlyList<IReadOnlyList<string>> tagsPerCard)
    {
        _cardCount = tagsPerCard.Count;
        _counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (var tags in tagsPerCard)
        foreach (var t in tags.Distinct(StringComparer.OrdinalIgnoreCase))
            _counts[t] = _counts.GetValueOrDefault(t) + 1;

        var texts = tagsPerCard.Select(t => string.Join("、", t.Select(Display))).Distinct().ToList();
        ValueText.Text = texts.Count switch
        {
            0 => "",
            1 => texts[0].Length == 0 ? "（無）" : texts[0],
            _ => "（多個）",
        };
        UpdateChecks();
    }

    private bool? StateOf(string item)
    {
        int n = _counts.GetValueOrDefault(item);
        return n == 0 ? false : n >= _cardCount ? true : null;
    }

    private void UpdateChecks()
    {
        foreach (var e in _items) e.IsChecked = StateOf(e.Value!);
    }

    private static string Display(string item) => item.Replace('\\', '/');

    /// <summary>跟 <see cref="Core.FileUtil.CheckItemPath"/> 一樣每一層各自去掉空白，才對得上實際的項目名稱。</summary>
    private static string Normalize(string item) =>
        string.Join('\\', item.Split('/', '\\').Select(p => p.Trim()).Where(p => p.Length > 0));

    #region 下拉面板開關

    private Window? _window;

    private void Toggle_Checked(object sender, RoutedEventArgs e)
    {
        if (_overlay.Parent is not Visual root || !root.IsAncestorOf(Toggle))
        {
            Toggle.IsChecked = false;
            return;
        }
        Opening?.Invoke(this);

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

        // 已經有的項目放到最上面
        _pinned.Clear();
        foreach (var k in _counts.Keys) _pinned.Add(k);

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
        Closed?.Invoke(this);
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
        var matched = _items
            .Where(i => f.Length == 0 || i.Text.Contains(f, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        // 沒有搜尋時第一個放「（無）」，但預設反白下一個，避免直接按 Enter 就清掉 tag
        var shown = (f.Length == 0 ? [_none] : Enumerable.Empty<Entry>())
            .Concat(matched.Where(i => _pinned.Contains(i.Value!)))
            .Concat(matched.Where(i => !_pinned.Contains(i.Value!)))
            .ToList();
        List.ItemsSource = shown;
        if (shown.Count > 0) List.SelectedIndex = shown[0] == _none && shown.Count > 1 ? 1 : 0;

        bool exact = matched.Any(i => string.Equals(i.Text, f.Replace('\\', '/'), StringComparison.CurrentCultureIgnoreCase));
        AddButton.Visibility = f.Length > 0 && !exact ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Content = $"新增「{f}」";
    }

    /// <summary>切換勾選：選取的卡都有時拿掉，否則全部加上。面板維持打開，可以接著勾下一個。</summary>
    private void Choose(Entry entry)
    {
        if (entry.Value == null)
        {
            Toggle.IsChecked = false;
            Cleared?.Invoke(this);
            return;
        }
        bool add = entry.IsChecked != true;
        if (add) _pinned.Add(entry.Value);
        Toggled?.Invoke(this, entry.Value, add);
    }

    /// <summary>新增輸入的項目，並清空搜尋接著找下一個。</summary>
    private void AddNew()
    {
        var text = FilterBox.Text.Trim();
        if (text.Length == 0) return;
        _pinned.Add(Normalize(text));
        Toggled?.Invoke(this, text, true);
        FilterBox.Clear();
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
                // 有篩選後的項目就切換它，否則新增；有搜尋文字時清空，方便接著輸入下一個
                if (AddButton.Visibility == Visibility.Visible && List.Items.Count == 0)
                    AddNew();
                else if (List.SelectedItem is Entry s)
                {
                    Choose(s);
                    if (s.Value != null && FilterBox.Text.Length > 0) FilterBox.Clear();
                }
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
        if (e.OriginalSource is FrameworkElement { DataContext: Entry s }) Choose(s);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && List.SelectedItem is Entry s)
        {
            Choose(s);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Toggle.IsChecked = false;
            e.Handled = true;
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddNew();
}
