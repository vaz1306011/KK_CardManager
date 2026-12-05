using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>讓 ScrollViewer 的捲動以動畫平滑移到目標位置，連續滾動時目標會累加。</summary>
public static class SmoothScroller
{
    /// <summary>越大越快追上目標；約 0.15 秒內走完大部分距離。</summary>
    private const double Speed = 18;

    private sealed class State
    {
        public double Current;
        public double Target;
    }

    /// <summary>滾輪一格捲動的距離（像素），跟一般瀏覽器差不多。</summary>
    private const double WheelPixels = 100;

    private static readonly Dictionary<(ScrollViewer Sv, bool Horizontal), State> Active = [];
    private static readonly Stopwatch Clock = new();
    private static TimeSpan _last;

    /// <summary>設在 ScrollViewer 或清單控制項上，滾輪改成平滑捲動。</summary>
    public static readonly DependencyProperty WheelProperty = DependencyProperty.RegisterAttached(
        "Wheel", typeof(bool), typeof(SmoothScroller), new PropertyMetadata(false, OnWheelChanged));

    public static bool GetWheel(UIElement element) => (bool)element.GetValue(WheelProperty);

    public static void SetWheel(UIElement element, bool value) => element.SetValue(WheelProperty, value);

    private static void OnWheelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (!(bool)e.NewValue) return;
        element.PreviewMouseWheel += OnPreviewMouseWheel;
        // 清單預設以「列」為捲動單位，改成像素才能平滑移動
        if (element is ItemsControl) VirtualizingPanel.SetScrollUnit(element, ScrollUnit.Pixel);
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var d = (DependencyObject)sender;
        if ((d as ScrollViewer ?? d.FindDescendant<ScrollViewer>()) is not { } sv) return;
        // 沒有東西可以捲時不攔，讓外層處理
        var max = Keyboard.Modifiers == ModifierKeys.Shift ? sv.ScrollableWidth : sv.ScrollableHeight;
        if (max <= 0) return;
        e.Handled = true;
        ScrollByWheel(sv, e.Delta);
    }

    /// <summary>滾輪一格平滑捲動固定距離，不受列高影響；按住 Shift 時改成左右捲動。捲動位置必須以像素為單位。</summary>
    public static void ScrollByWheel(ScrollViewer sv, int wheelDelta)
    {
        var delta = -wheelDelta * WheelPixels / Mouse.MouseWheelDeltaForOneLine;
        Scroll(sv, Keyboard.Modifiers == ModifierKeys.Shift, delta);
    }

    private static void Scroll(ScrollViewer sv, bool horizontal, double delta)
    {
        if (!Active.TryGetValue((sv, horizontal), out var s))
        {
            var offset = horizontal ? sv.HorizontalOffset : sv.VerticalOffset;
            s = new State { Current = offset, Target = offset };
            Active[(sv, horizontal)] = s;
        }
        var max = horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
        s.Target = Math.Clamp(s.Target + delta, 0, max);

        if (!Clock.IsRunning)
        {
            Clock.Restart();
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        var now = Clock.Elapsed;
        var dt = Math.Min((now - _last).TotalSeconds, 0.05);
        _last = now;
        var t = 1 - Math.Exp(-Speed * dt);

        foreach (var (key, s) in Active.ToList())
        {
            s.Current += (s.Target - s.Current) * t;
            if (Math.Abs(s.Target - s.Current) < 0.5)
            {
                s.Current = s.Target;
                Active.Remove(key);
            }
            if (key.Horizontal) key.Sv.ScrollToHorizontalOffset(s.Current);
            else key.Sv.ScrollToVerticalOffset(s.Current);
        }

        if (Active.Count == 0)
        {
            CompositionTarget.Rendering -= OnRendering;
            Clock.Stop();
        }
    }
}
