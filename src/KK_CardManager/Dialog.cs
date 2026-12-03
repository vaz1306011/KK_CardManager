using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>
/// 取代 MessageBox 的對話框，跟隨 app 的主題（深色 / 淺色）。用法和 MessageBox.Show 相同。
/// </summary>
public sealed class Dialog : Window
{
    private MessageBoxResult _result;

    private Dialog(string message, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult cancelResult)
    {
        Title = title;
        _result = cancelResult;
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
        foreach (var (label, result, isDefault, isCancel) in ButtonsFor(buttons))
        {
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
                _result = result;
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
        var dlg = new Dialog(message, title, buttons, image, cancel) { Owner = owner };
        dlg.ShowDialog();
        return dlg._result;
    }
}
