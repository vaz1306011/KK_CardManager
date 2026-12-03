using System.Diagnostics;
using System.Windows.Controls;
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

    private static readonly Dictionary<(ScrollViewer Sv, bool Horizontal), State> Active = [];
    private static readonly Stopwatch Clock = new();
    private static TimeSpan _last;

    public static void ScrollBy(ScrollViewer sv, double delta) => Scroll(sv, false, delta);

    public static void ScrollHorizontallyBy(ScrollViewer sv, double delta) => Scroll(sv, true, delta);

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
