using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>讓 ScrollViewer 的垂直捲動以動畫平滑移到目標位置，連續滾動時目標會累加。</summary>
public static class SmoothScroller
{
    /// <summary>越大越快追上目標；約 0.15 秒內走完大部分距離。</summary>
    private const double Speed = 18;

    private sealed class State
    {
        public double Current;
        public double Target;
    }

    private static readonly Dictionary<ScrollViewer, State> Active = [];
    private static readonly Stopwatch Clock = new();
    private static TimeSpan _last;

    public static void ScrollBy(ScrollViewer sv, double delta)
    {
        if (!Active.TryGetValue(sv, out var s))
        {
            s = new State { Current = sv.VerticalOffset, Target = sv.VerticalOffset };
            Active[sv] = s;
        }
        s.Target = Math.Clamp(s.Target + delta, 0, sv.ScrollableHeight);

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

        foreach (var (sv, s) in Active.ToList())
        {
            s.Current += (s.Target - s.Current) * t;
            if (Math.Abs(s.Target - s.Current) < 0.5)
            {
                s.Current = s.Target;
                Active.Remove(sv);
            }
            sv.ScrollToVerticalOffset(s.Current);
        }

        if (Active.Count == 0)
        {
            CompositionTarget.Rendering -= OnRendering;
            Clock.Stop();
        }
    }
}
