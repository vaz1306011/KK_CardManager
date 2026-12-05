using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>
/// 取代 MessageBox 的對話框，跟隨 app 的主題（深色 / 淺色）。
/// 開著時主視窗也能操作（像獨立的視窗），需要結果的用 await 等使用者回答。
/// </summary>
public sealed class Dialog : Window
{
    /// <summary>按下的按鈕索引；直接關閉視窗時是 -1。</summary>
    private int _clicked = -1;

    /// <summary>輸入框，只有 <see cref="Input"/> 和 <see cref="InputFields"/> 會用到。</summary>
    private readonly List<TextBox> _inputs = [];

    /// <summary>勾選框，只有 <see cref="Checklist"/> 會用到。</summary>
    private readonly List<CheckBox> _checks = [];

    private Dialog(string message, string title, IEnumerable<(string Label, bool IsDefault, bool IsCancel)> buttons, MessageBoxImage image,
        IReadOnlyList<(string? Label, string Value)>? inputs = null, IReadOnlyList<(string Label, bool Checked)>? checks = null)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 360;
        MaxWidth = 640;

        // 內容區
        var body = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (Glyph(image) is var (glyph, color))
        {
            body.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 28,
                Foreground = new SolidColorBrush(color),
                Margin = new Thickness(0, 2, 16, 0),
                VerticalAlignment = VerticalAlignment.Top,
            });
        }

        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 22 };
        var scroll = new ScrollViewer
        {
            Content = text,
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        SmoothScroller.SetWheel(scroll, true);
        if (inputs is { Count: > 0 })
        {
            // 有標籤時左邊放標籤、右邊放輸入框
            var fields = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < inputs.Count; i++)
            {
                var (label, value) = inputs[i];
                fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var box = new TextBox { Text = value, Margin = new Thickness(0, 8, 0, 0), FontSize = 14 };
                Grid.SetRow(box, i);
                Grid.SetColumn(box, 1);
                if (label != null)
                {
                    var tb = new TextBlock
                    {
                        Text = label,
                        FontSize = 14,
                        Margin = new Thickness(0, 8, 12, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetRow(tb, i);
                    fields.Children.Add(tb);
                }
                else
                {
                    Grid.SetColumn(box, 0);
                    Grid.SetColumnSpan(box, 2);
                }
                fields.Children.Add(box);
                _inputs.Add(box);
                KeepClearButtonVisible(box);
            }
            var stack = new StackPanel();
            stack.Children.Add(scroll);
            stack.Children.Add(fields);
            Grid.SetColumn(stack, 1);
            body.Children.Add(stack);
            Loaded += (_, _) =>
            {
                _inputs[0].Focus();
                _inputs[0].SelectAll();
            };
        }
        else if (checks is { Count: > 0 })
        {
            var stack = new StackPanel();
            stack.Children.Add(scroll);
            foreach (var (label, isChecked) in checks)
            {
                var box = new CheckBox { Content = label, IsChecked = isChecked, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) };
                stack.Children.Add(box);
                _checks.Add(box);
            }
            Grid.SetColumn(stack, 1);
            body.Children.Add(stack);
        }
        else
        {
            Grid.SetColumn(scroll, 1);
            body.Children.Add(scroll);
        }

        // 按鈕列（和內容區用不同底色區隔，類似 Windows 11 的對話框）
        var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        int index = 0;
        foreach (var (label, isDefault, isCancel) in buttons)
        {
            int i = index++;
            var b = new Button
            {
                Content = label,
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = isDefault,
                IsCancel = isCancel,
            };
            if (isDefault && TryFindResource("AccentButtonStyle") is Style accent) b.Style = accent;
            b.Click += (_, _) =>
            {
                _clicked = i;
                Close();
            };
            buttonPanel.Children.Add(b);
        }
        var footer = new Border { Padding = new Thickness(24, 16, 24, 16), Child = buttonPanel };
        footer.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>
    /// Fluent 主題的輸入框只在有焦點時顯示清除按鈕；這裡改成只要有文字就顯示
    /// （直接設定範本內按鈕的 Visibility，優先權高於範本的觸發器）。
    /// </summary>
    private static void KeepClearButtonVisible(TextBox box)
    {
        void Update()
        {
            if (box.Template?.FindName("DeleteButton", box) is UIElement clear)
                clear.Visibility = box.Text.Length > 0 && box.IsEnabled && !box.IsReadOnly ? Visibility.Visible : Visibility.Collapsed;
        }
        box.Loaded += (_, _) => Update();
        box.TextChanged += (_, _) => Update();
    }

    private static (string, Color)? Glyph(MessageBoxImage image) => image switch
    {
        MessageBoxImage.Warning => ("", Color.FromRgb(0xFC, 0xE1, 0x00)),
        MessageBoxImage.Error => ("", Color.FromRgb(0xFF, 0x99, 0xA4)),
        MessageBoxImage.Question => ("", Color.FromRgb(0x60, 0xCD, 0xFF)),
        MessageBoxImage.Information => ("", Color.FromRgb(0x60, 0xCD, 0xFF)),
        _ => null,
    };

    private static IEnumerable<(string, MessageBoxResult, bool, bool)> ButtonsFor(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OKCancel => [("確定", MessageBoxResult.OK, true, false), ("取消", MessageBoxResult.Cancel, false, true)],
        MessageBoxButton.YesNo => [("是", MessageBoxResult.Yes, true, false), ("否", MessageBoxResult.No, false, true)],
        MessageBoxButton.YesNoCancel =>
        [
            ("是", MessageBoxResult.Yes, true, false), ("否", MessageBoxResult.No, false, false),
            ("取消", MessageBoxResult.Cancel, false, true),
        ],
        _ => [("確定", MessageBoxResult.OK, true, true)],
    };

    /// <summary>顯示訊息就好，不等使用者關閉。</summary>
    public static void Show(Window owner, string message, string title, MessageBoxImage image = MessageBoxImage.None) =>
        _ = ShowAsync(owner, message, title, MessageBoxButton.OK, image);

    public static async Task<MessageBoxResult> ShowAsync(Window owner, string message, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        var cancel = buttons switch
        {
            MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.OK,
        };
        var list = ButtonsFor(buttons).ToList();
        var dlg = new Dialog(message, title, list.Select(b => (b.Item1, b.Item3, b.Item4)), image).Floating(owner);
        await dlg.ShowAndWaitAsync();
        return dlg._clicked >= 0 ? list[dlg._clicked].Item2 : cancel;
    }

    /// <summary>每個選項一個按鈕，外加「取消」；傳回選到的索引，取消時是 -1。</summary>
    public static async Task<int> ChooseAsync(Window owner, string message, string title, IReadOnlyList<string> options)
    {
        var buttons = options.Select(o => (o, false, false)).Append(("取消", false, true));
        var dlg = new Dialog(message, title, buttons, MessageBoxImage.Question).Floating(owner);
        await dlg.ShowAndWaitAsync();
        return dlg._clicked >= 0 && dlg._clicked < options.Count ? dlg._clicked : -1;
    }

    /// <summary>列出多個勾選框讓使用者勾選；取消時傳回 null。</summary>
    public static async Task<bool[]?> ChecklistAsync(Window owner, string message, string title,
        IReadOnlyList<(string Label, bool Checked)> items)
    {
        var buttons = new[] { ("確定", true, false), ("取消", false, true) };
        var dlg = new Dialog(message, title, buttons, MessageBoxImage.None, null, items).Floating(owner);
        await dlg.ShowAndWaitAsync();
        return dlg._clicked == 0 ? dlg._checks.Select(b => b.IsChecked == true).ToArray() : null;
    }

    /// <summary>讓使用者輸入一行文字；取消時傳回 null。</summary>
    public static async Task<string?> InputAsync(Window owner, string message, string title, string initial = "") =>
        (await InputFieldsAsync(owner, message, title, [(null, initial)]))?[0];

    /// <summary>讓使用者輸入多個欄位（每個欄位可加標籤）；取消時傳回 null。</summary>
    public static async Task<string[]?> InputFieldsAsync(Window owner, string message, string title,
        IReadOnlyList<(string? Label, string Value)> fields)
    {
        var buttons = new[] { ("確定", true, false), ("取消", false, true) };
        var dlg = new Dialog(message, title, buttons, MessageBoxImage.None, fields).Floating(owner);
        await dlg.ShowAndWaitAsync();
        return dlg._clicked == 0 ? dlg._inputs.Select(b => b.Text).ToArray() : null;
    }
}
