using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KK_CardManager;

public static partial class DialogWindow
{
    private const int GWL_STYLE = -16;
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

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}
