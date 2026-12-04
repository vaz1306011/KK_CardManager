using System;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using HarmonyLib;

namespace KK_CardManager.Renderer;

/// <summary>
/// 載入遊戲和畫圖期間先不清沒用到的資源。每換一套服裝遊戲都會要求清一次，模組多的時候每次卡住約 0.3 秒；
/// IllusionFixes 的 ResourceUnloadOptimizations 本來在記憶體充足時就會略過，這裡把門檻放寬，
/// 記憶體快滿時照常清。每張卡畫完後恢復原本的行為。沒裝那個外掛時什麼都不做。
/// </summary>
internal static class SkipCleanup
{
    /// <summary>記憶體用量到這個百分比就不略過。</summary>
    private const uint MaxMemoryLoad = 90;

    /// <summary>可用的分頁檔低於這個大小就不略過。</summary>
    private const ulong MinPageFile = 2UL << 30;

    public static bool Active;

    public static void Install(ManualLogSource log)
    {
        try
        {
            var type = AccessTools.TypeByName("IllusionFixes.ResourceUnloadOptimizations");
            var method = type == null ? null : AccessTools.Method(type, "PlentyOfMemory");
            if (method == null) return;
            new Harmony(OutfitRenderer.Guid + ".cleanup").Patch(method,
                prefix: new HarmonyMethod(typeof(SkipCleanup).GetMethod(nameof(PlentyOfMemory), BindingFlags.Static | BindingFlags.NonPublic)));
        }
        catch (Exception ex)
        {
            // 掛不上就照常清理，只是畫得比較慢
            log.LogWarning("Cannot skip resource cleanup: " + ex.Message);
        }
    }

    private static bool PlentyOfMemory(ref bool __result)
    {
        if (!Active) return true;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
        if (!GlobalMemoryStatusEx(ref status) || status.MemoryLoad >= MaxMemoryLoad || status.AvailablePageFile < MinPageFile) return true;
        __result = true;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
