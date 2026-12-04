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
    /// 讓視窗像獨立的視窗：先用 <paramref name="owner"/> 決定初始位置（置中在它上面），
    /// 顯示出來後解除 Windows 的擁有關係並顯示在工作列，不會一直蓋在原本的視窗上面。
    /// 搭配 <see cref="ShowAndWaitAsync"/> 開啟，開著時原本的視窗也能操作。
    /// </summary>
    /// <remarks>
    /// WPF 這邊仍記得 Owner，原本的視窗關閉時會一起關掉。
    /// 不用 ShowDialog：顯示後 WPF 不准改 <see cref="Window.Owner"/>，而且會停用原本的視窗。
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
        // 沒有擁有關係後，關閉時 Windows 不一定會回到原本的視窗（可能跳到其他程式），自己切回去
        bool wasActive = false;
        window.Closing += (_, e) => wasActive = !e.Cancel && window.IsActive;
        window.Closed += (_, _) =>
        {
            if (wasActive && owner.IsVisible) owner.Activate();
        };
        return window;
    }

    /// <summary>顯示視窗（不停用其他視窗），關閉時完成。</summary>
    public static Task ShowAndWaitAsync(this Window window)
    {
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        return closed.Task;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
