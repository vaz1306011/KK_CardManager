using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KK_CardManager;

/// <summary>
/// 看大圖：左右鍵切換上一張 / 下一張，滾輪縮放、拖曳移動，雙擊或按 0 回到符合視窗大小，Esc 關閉。
/// </summary>
public sealed class ImageViewerWindow : Window
{
    private readonly IReadOnlyList<(string Title, BitmapSource Image)> _images;
    private readonly string _baseTitle;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x20)),
    };
    private readonly ScaleTransform _scale = new();
    private int _index;
    private double _zoom = 1;
    private Point? _dragStart;
    private Point _dragOffset;

    public ImageViewerWindow(string baseTitle, IReadOnlyList<(string Title, BitmapSource Image)> images, int index)
    {
        _baseTitle = baseTitle;
        _images = images;
        Width = 860;
        Height = 900;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.LayoutTransform = _scale;
        _scroll.Content = _image;
        _scroll.SizeChanged += (_, _) => ApplyZoom();
        Content = _scroll;

        PreviewKeyDown += OnKeyDown;
        _scroll.PreviewMouseWheel += OnWheel;
        _scroll.PreviewMouseLeftButtonDown += OnMouseDown;
        _scroll.PreviewMouseMove += OnMouseMove;
        _scroll.PreviewMouseLeftButtonUp += (_, _) =>
        {
            _dragStart = null;
            _scroll.ReleaseMouseCapture();
        };
        Show(index);
    }

    private void Show(int index)
    {
        if (_images.Count == 0) return;
        _index = (index % _images.Count + _images.Count) % _images.Count;
        var (title, image) = _images[_index];
        _image.Source = image;
        Title = _images.Count > 1 ? $"{_baseTitle} - {title}（{_index + 1} / {_images.Count}）" : $"{_baseTitle} - {title}";
        _zoom = 1;
        ApplyZoom();
    }

    /// <summary>縮放倍率 1 表示整張圖剛好放進視窗。</summary>
    private void ApplyZoom()
    {
        if (_image.Source is not BitmapSource bmp || _scroll.ViewportWidth <= 0) return;
        double fit = Math.Min(_scroll.ActualWidth / bmp.PixelWidth, _scroll.ActualHeight / bmp.PixelHeight);
        _image.Width = bmp.PixelWidth;
        _image.Height = bmp.PixelHeight;
        _scale.ScaleX = _scale.ScaleY = fit * _zoom;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Left:
            case Key.PageUp:
                Show(_index - 1);
                break;
            case Key.Right:
            case Key.PageDown:
            case Key.Space:
                Show(_index + 1);
                break;
            case Key.D0:
            case Key.NumPad0:
                _zoom = 1;
                ApplyZoom();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        // 以滑鼠位置為中心縮放
        var mouse = e.GetPosition(_scroll);
        double oldScale = _scale.ScaleX;
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.25 : 0.8), 1, 8);
        ApplyZoom();
        double ratio = _scale.ScaleX / oldScale;
        _scroll.UpdateLayout();
        _scroll.ScrollToHorizontalOffset((_scroll.HorizontalOffset + mouse.X) * ratio - mouse.X);
        _scroll.ScrollToVerticalOffset((_scroll.VerticalOffset + mouse.Y) * ratio - mouse.Y);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _zoom = 1;
            ApplyZoom();
            e.Handled = true;
            return;
        }
        _dragStart = e.GetPosition(_scroll);
        _dragOffset = new Point(_scroll.HorizontalOffset, _scroll.VerticalOffset);
        _scroll.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        var p = e.GetPosition(_scroll);
        _scroll.ScrollToHorizontalOffset(_dragOffset.X - (p.X - start.X));
        _scroll.ScrollToVerticalOffset(_dragOffset.Y - (p.Y - start.Y));
    }
}
