using System.IO;

namespace KK_CardManager.Core;

/// <summary>程式自己的資料（預覽圖快取、歷史紀錄等）放的地方；測試時換成暫存資料夾。</summary>
public static class AppPaths
{
    public static string LocalData { get; internal set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KK_CardManager");

    /// <summary>歷史紀錄（動作和改之前的卡片內容）。</summary>
    public static string History => Path.Combine(LocalData, "history");

    /// <summary>遊戲外掛在覆寫、刪除卡片前留下的備份（外掛固定寫到這裡）。</summary>
    public static string GameBackups => Path.Combine(LocalData, "game-backups");
}
