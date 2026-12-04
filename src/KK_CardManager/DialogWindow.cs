using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace KK_CardManager;

public static partial class DialogWindow
{
    private const int GWL_STYLE = -16;
    private const int GWLP_HWNDPARENT = -8;
    private const nint WS_MINIMIZEBOX = 0x00020000;
    private const nint WS_MAXIMIZEBOX = 0x00010000;
    private const int WM_SETCURSOR = 0x0020;
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;

    /// <summary>
    /// 拿掉標題列的最小化、最大化按鈕。對話框不需要最大化，
    /// 要切到後面時直接點其他視窗或工作列就好。
    /// </summary>
    public static void HideMinMaxButtons(Window window) =>
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            SetWindowLongPtr(hwnd, GWL_STYLE, GetWindowLongPtr(hwnd, GWL_STYLE) & ~(WS_MINIMIZEBOX | WS_MAXIMIZEBOX));
        };

    /// <summary>
    /// 先用 <paramref name="owner"/> 決定初始位置（置中在它上面），顯示出來後解除 Windows 的擁有關係並顯示在工作列，
    /// 讓視窗不會一直蓋在原本的視窗上面，可以切換到後面。
    /// </summary>
    /// <remarks>
    /// ShowDialog 顯示後 WPF 不准改 <see cref="Window.Owner"/>（WindowInteropHelper.Owner 也一樣），會丟例外讓程式當掉，
    /// 所以直接改 Win32 的 owner。WPF 那邊仍記得 Owner，關閉對話框時會回到原本的視窗、主視窗關閉時也會一起關掉。
    /// 沒有擁有關係後，ShowDialog 停用的主視窗被點時 Windows 不會再把對話框帶到前面，改由 <see cref="BringModalToFront"/> 處理。
    /// </remarks>
    public static T Floating<T>(this T window, Window owner) where T : Window
    {
        window.Owner = owner;
        window.ShowInTaskbar = true;
        var ownerSource = PresentationSource.FromVisual(owner) as HwndSource;
        HwndSourceHook hook = BringModalToFront;
        window.Loaded += (_, _) =>
        {
            ownerSource?.AddHook(hook);
            window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != 0) SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, 0);
            });
        };
        window.Closed += (_, _) => ownerSource?.RemoveHook(hook);
        return window;
    }

    /// <summary>
    /// 對話框開著時主視窗被停用，被點到時把開著的對話框帶到前面
    /// （原本由 Windows 依擁有關係處理，對話框被其他程式蓋住時才不會看起來像卡死）。
    /// </summary>
    internal static IntPtr BringModalToFront(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_SETCURSOR || IsWindowEnabled(hwnd)) return 0;
        int mouse = (int)(((long)lParam >> 16) & 0xFFFF);
        if (mouse is not (WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)) return 0;
        // 對話框裡再開對話框時，只有最後開的那個是啟用的
        var target = Application.Current?.Windows.OfType<Window>()
            .LastOrDefault(w => w.IsVisible && IsWindowEnabled(new WindowInteropHelper(w).Handle));
        if (target == null) return 0;
        if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
        target.Activate();
        handled = true;
        return 1;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(nint hWnd);
}
