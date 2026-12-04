using System.IO;
using System.Runtime.CompilerServices;
using KK_CardManager.Core;

namespace KK_CardManager.Tests.TestUtil;

/// <summary>測試一開始就把程式的資料夾換成暫存資料夾，不會讀到或改到這台電腦上真的背景遊戲、預覽圖快取和歷史紀錄。</summary>
internal static class AppData
{
    [ModuleInitializer]
    internal static void Init() =>
        AppPaths.LocalData = Path.Combine(Path.GetTempPath(), "KK_CardManager.Tests", "app-data-" + Environment.ProcessId);
}
