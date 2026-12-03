using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>
/// 取代 MessageBox 的對話框，跟隨 app 的主題（深色 / 淺色）。用法和 MessageBox.Show 相同。
/// </summary>
public sealed class Dialog : Window
{
    /// <summary>按下的按鈕索引；直接關閉視窗時是 -1。</summary>
    private int _clicked = -1;

    private Dialog(string message, string title, IEnumerable<(string Label, bool IsDefault, bool IsCancel)> buttons, MessageBoxImage image)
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
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);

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
                DialogResult = true;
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

    public static MessageBoxResult Show(Window owner, string message, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        var cancel = buttons switch
        {
            MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.OK,
        };
        var list = ButtonsFor(buttons).ToList();
        var dlg = new Dialog(message, title, list.Select(b => (b.Item1, b.Item3, b.Item4)), image) { Owner = owner };
        dlg.ShowDialog();
        return dlg._clicked >= 0 ? list[dlg._clicked].Item2 : cancel;
    }

    /// <summary>每個選項一個按鈕，外加「取消」；傳回選到的索引，取消時是 -1。</summary>
    public static int Choose(Window owner, string message, string title, IReadOnlyList<string> options)
    {
        var buttons = options.Select(o => (o, false, false)).Append(("取消", false, true));
        var dlg = new Dialog(message, title, buttons, MessageBoxImage.Question) { Owner = owner };
        dlg.ShowDialog();
        return dlg._clicked < options.Count ? dlg._clicked : -1;
    }
}
