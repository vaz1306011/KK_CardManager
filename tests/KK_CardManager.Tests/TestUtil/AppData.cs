using System.IO;
using System.Runtime.CompilerServices;
using KK_CardManager.Core;

namespace KK_CardManager.Tests.TestUtil;

/// <summary>測試一開始就把程式的資料夾換成暫存資料夾，不會讀到或改到這台電腦上真的背景遊戲和預覽圖快取。</summary>
internal static class AppData
{
    [ModuleInitializer]
    internal static void Init() =>
        OutfitRenders.BaseDir = Path.Combine(Path.GetTempPath(), "KK_CardManager.Tests", "app-data-" + Environment.ProcessId);
}
