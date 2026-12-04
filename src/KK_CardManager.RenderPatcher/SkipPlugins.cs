using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

namespace KK_CardManager.RenderPatcher;

/// <summary>
/// KK_CardManager 用 --kkcm-render 啟動 CharaStudio 畫預覽圖時，不載入畫圖用不到的外掛（翻譯、搜尋、錄影、
/// 開發工具等），啟動比較快、吃的記憶體比較少。平常開遊戲什麼都不做。
///
/// BepInEx 5 的 patcher：放在 BepInEx\patchers，在載入外掛之前執行。
/// 做法是讓這些外掛回報「只在別的程式執行」，BepInEx 就會照一般的程序篩選略過它們；
/// 一定要依賴它們的外掛會跟著略過。只列不影響角色外觀的外掛。
/// </summary>
public static class SkipPlugins
{
    private const string ArgName = "--kkcm-render";

    /// <summary>要略過的外掛（dll 檔名）。</summary>
    private static readonly HashSet<string> Skipped = new HashSet<string>(new[]
    {
        // 道具搜尋和道具清單：啟動時要掃過所有模組道具
        "KK_QuickAccessBox.dll",
        "KK_AccessoriesToStudioItems.dll",
        // 開發和除錯工具
        "RuntimeUnityEditor.Bepin5.dll",
        "KK_CheatTools.dll",
        "FPSCounter.dll",
        // 錄影、背景音樂、自動存檔（截圖外掛 Screencap 被 ShaderSwapper 等影響外觀的外掛依賴，不能略過）
        "VideoExport.dll",
        "TheBirdOfHermes.KK.dll",
        "BGMLoader.dll",
        "KK_Autosave.dll",
        // Studio 的操作介面
        "KK_BrowserFolders.dll",
        "KK_BrowserFolders_Party.dll",
        "KK_StudioSceneNavigation.dll",
        "KK_StudioSceneLoadedSound.dll",
        "KK_StudioKeybinds.dll",
        "PoseLib.KK.dll",
        "MassShaderEditor.Koikatu.dll",
        "MaterialEditorClipboard.Koikatu.dll",
        "LockOnPlugin.Koikatu.dll",
        "TitleShortcuts.Koikatu.dll",
        "DragAndDrop.Koikatu.dll",
        "AnimationLoader.Koikatu.dll",
        "KK_MobAdder.dll",
    }, StringComparer.OrdinalIgnoreCase);

    /// <summary>翻譯外掛：略過時要同時處理 KKAPI（見 <see cref="StubTranslation"/>），處理不了就照常載入。</summary>
    private static readonly string[] Translators =
    {
        "XUnity.AutoTranslator.Plugin.BepInEx.dll",
        "KK_TextResourceRedirector.dll",
        "KK_TranslationHelper.dll",
        "KK_TranslationCacheCleaner.dll",
    };

    private static ManualLogSource _log;

    /// <summary>不修改任何遊戲組件。</summary>
    public static IEnumerable<string> TargetDLLs => new string[0];

    public static void Patch(AssemblyDefinition assembly)
    {
    }

    /// <summary>BepInEx 在其他 patcher 都處理完、載入外掛之前呼叫。</summary>
    public static void Finish()
    {
        if (!Environment.GetCommandLineArgs().Contains(ArgName)) return;
        _log = Logger.CreateLogSource("KK_CardManager Render Patcher");
        try
        {
            new Harmony("kk_cardmanager.renderpatcher").Patch(
                AccessTools.PropertyGetter(typeof(PluginInfo), nameof(PluginInfo.Processes)),
                postfix: new HarmonyMethod(typeof(SkipPlugins), nameof(ProcessesPostfix)));
            if (StubTranslation.Prepare(_log)) Skipped.UnionWith(Translators);
        }
        catch (Exception ex)
        {
            // 掛不上就照常載入全部外掛，只是啟動比較慢
            _log.LogWarning("Cannot skip plugins: " + ex.Message);
        }
    }

    private static void ProcessesPostfix(PluginInfo __instance, ref IEnumerable<BepInProcess> __result)
    {
        var file = __instance.Location;
        if (!string.IsNullOrEmpty(file) && Skipped.Contains(Path.GetFileName(file)))
            __result = new[] { new BepInProcess("not needed for KK_CardManager preview") };
    }
}
