using System.Windows;
using System.Windows.Interop;

namespace KK_CardManager;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, VK_CONTROL = 0x11;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // WPF 把 Ctrl 交給輸入法時用的是左右 Ctrl 的鍵碼，自然輸入法會把它當成一般按鍵而直接確認組字，
        // 導致 Ctrl+Q 等選字快捷鍵失效。Ctrl 本身不交給 WPF 處理，輸入法與 WPF 的快捷鍵都改從鍵盤狀態判斷 Ctrl。
        ComponentDispatcher.ThreadPreprocessMessage += (ref MSG m, ref bool handled) =>
        {
            if (m.message is WM_KEYDOWN or WM_KEYUP && (int)m.wParam == VK_CONTROL)
                handled = true;
        };
    }
}
