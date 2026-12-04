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

    /// <summary>
    /// 拿掉標題列的最小化、最大化按鈕。可調整大小的對話框預設會有這兩個按鈕，
    /// 但對話框最小化時擁有它的主視窗也會跟著不見，最大化對對話框也沒有用。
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
    /// </remarks>
    public static T Floating<T>(this T window, Window owner) where T : Window
    {
        window.Owner = owner;
        window.ShowInTaskbar = true;
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != 0) SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, 0);
        });
        return window;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
