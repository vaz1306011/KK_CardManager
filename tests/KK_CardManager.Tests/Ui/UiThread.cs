using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace KK_CardManager.Tests.Ui;

/// <summary>開啟對話框測試的結果。</summary>
public sealed class DialogReport
{
    /// <summary>被開出來的對話框類型，沒開出來時為 null（視窗本身屬於 UI 執行緒，測試執行緒不能碰）。</summary>
    public Type? DialogType { get; set; }

    /// <summary>開啟後 Windows 的擁有者已經解除（不會一直蓋在主視窗上面）。</summary>
    public bool NativeOwnerCleared { get; set; }

    /// <summary>對話框開著時主視窗還能操作（沒有被停用）。</summary>
    public bool OwnerEnabled { get; set; }

    /// <summary>對話框有顯示在工作列（被其他視窗蓋住時找得回來）。</summary>
    public bool ShowInTaskbar { get; set; }

    /// <summary>開啟時或對話框開著時 UI 執行緒上丟出的例外（會讓程式當掉的那種）。</summary>
    public List<Exception> Errors { get; } = [];

    /// <summary>對話框關閉、或出錯時完成。</summary>
    internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// 所有 UI 測試共用的 STA 執行緒和 WPF Application（一個程序只能有一個 Application），視窗開在看不到的桌面上。
/// 對話框用 <see cref="OpenDialog"/> 開啟：等它載入、檢查狀態後由測試操作或直接關閉，
/// 超過時間沒有結束就當作卡死，測試失敗而不是整個測試卡住。
/// </summary>
public static class UiThread
{
    private const uint GW_OWNER = 4;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    private const uint DESKTOP_ALL_ACCESS = 0x01FF;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, uint dwFlags,
        uint dwDesiredAccess, IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    /// <summary>
    /// 讓目前的執行緒在另一個看不到的桌面上開視窗：視窗照常建立、顯示、操作，但不會出現在使用者的畫面上，
    /// 跑測試時不會一直閃視窗（開在螢幕外面會被 Windows 拉回最近的螢幕）。
    /// 執行緒有任何視窗後就不能換桌面，而 STA 初始化 COM 時會建立隱藏視窗，
    /// 所以先解除執行緒啟動時的 COM 初始化（隱藏視窗跟著消失），切換桌面後再重新初始化成 STA（WPF 需要）。
    /// </summary>
    private static void UseHiddenDesktop()
    {
        CoUninitialize();
        var desktop = CreateDesktop("KK_CardManager_Tests", IntPtr.Zero, IntPtr.Zero, 0, DESKTOP_ALL_ACCESS, IntPtr.Zero);
        if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop))
            throw new InvalidOperationException($"無法切換到測試用的桌面（錯誤碼 {Marshal.GetLastWin32Error()}）");
        int hr = OleInitialize(IntPtr.Zero);
        if (hr < 0 || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException($"無法把測試執行緒初始化成 STA（0x{hr:X8}）");
    }

    private static readonly Lazy<Dispatcher> Instance = new(Start);
    private static DialogReport? _current;

    /// <summary>對話框從開啟到關閉的時間上限，超過就算卡死。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static Dispatcher Dispatcher => Instance.Value;

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            UseHiddenDesktop();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) =>
            {
                // 原本會讓程式當掉的例外：記下來、關掉開著的視窗讓測試結束
                e.Handled = true;
                if (_current is { } r)
                {
                    r.Errors.Add(e.Exception);
                    r.Done.TrySetResult();
                    // 例外可能發生在視窗載入途中，這時關不掉，等目前的處理結束再關
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, CloseAll);
                }
            };
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WPF UI tests",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private static void CloseAll()
    {
        foreach (var w in Application.Current.Windows.OfType<Window>().ToList())
            try { w.Close(); } catch (Exception) { }
    }

    /// <summary>
    /// 建一個主視窗，用 <paramref name="open"/> 從它開出對話框，
    /// 對話框載入後交給 <paramref name="interact"/> 操作（預設直接關閉），等對話框關掉才結束。
    /// </summary>
    public static async Task<DialogReport> OpenDialog(Action<Window> open, Action<Window>? interact = null)
    {
        var report = new DialogReport();
        var done = report.Done;
        Window? owner = null;
        HashSet<Window> before = [];

        // ShowDialog 會一直佔著這個呼叫到對話框關閉，所以不在這裡等，下面連同 done 一起限時等待
        var opening = Dispatcher.InvokeAsync(() =>
        {
            _current = report;
            // 前面測試沒關掉的視窗不算，只找這次開出來的
            before = Application.Current.Windows.OfType<Window>().ToHashSet();
            owner = new Window
            {
                Title = "測試主視窗",
                Width = 800,
                Height = 600,
                Left = 100,
                Top = 100,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
            };
            owner.Show();

            var started = DateTime.UtcNow;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (_, _) =>
            {
                // 已經結束（例如出錯）就停掉，免得抓到下一個測試的對話框
                if (done.Task.IsCompleted)
                {
                    timer.Stop();
                    return;
                }
                var dlg = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w != owner && !before.Contains(w) && w.IsLoaded);
                if (dlg == null) return;
                var hwnd = new WindowInteropHelper(dlg).Handle;
                bool cleared = GetWindow(hwnd, GW_OWNER) == IntPtr.Zero;
                // 擁有者是在載入後才解除的，給它一點時間
                if (!cleared && DateTime.UtcNow - started < TimeSpan.FromSeconds(3)) return;
                timer.Stop();
                report.DialogType = dlg.GetType();
                report.NativeOwnerCleared = cleared;
                report.ShowInTaskbar = dlg.ShowInTaskbar;
                report.OwnerEnabled = IsWindowEnabled(new WindowInteropHelper(owner).Handle);
                dlg.Closed += (_, _) => done.TrySetResult();
                try
                {
                    (interact ?? (w => w.Close()))(dlg);
                }
                catch (Exception ex)
                {
                    report.Errors.Add(ex);
                    dlg.Close();
                }
            };
            timer.Start();

            try
            {
                open(owner);
            }
            catch (Exception ex)
            {
                report.Errors.Add(ex);
                timer.Stop();
                done.TrySetResult();
            }
        });

        try
        {
            await done.Task.WaitAsync(Timeout);
            // 出錯時對話框可能關不掉，ShowDialog 不會返回，不用等，直接讓測試失敗
            if (report.Errors.Count > 0)
                throw new InvalidOperationException("UI 執行緒上發生例外（實際執行時程式會當掉）："
                    + string.Concat(report.Errors.Select(e => Environment.NewLine + e)));
            await opening.Task.WaitAsync(Timeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"對話框 {Timeout.TotalSeconds} 秒內沒有開啟或關閉，UI 可能卡死了"
                + string.Concat(report.Errors.Select(e => Environment.NewLine + e)));
        }
        finally
        {
            // 不論成敗都關掉這次開的視窗，免得下一個測試抓錯；UI 執行緒真的卡住時不等它
            var cleanup = Dispatcher.InvokeAsync(() =>
            {
                foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => !before.Contains(w)).ToList())
                    try { w.Close(); } catch (Exception) { }
                _current = null;
            });
            try { await cleanup.Task.WaitAsync(TimeSpan.FromSeconds(3)); } catch (TimeoutException) { }
        }
        return report;
    }
}
