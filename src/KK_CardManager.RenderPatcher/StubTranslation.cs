using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

namespace KK_CardManager.RenderPatcher;

/// <summary>
/// 略過翻譯外掛（XUnity AutoTranslator）需要的配合：KKAPI 只要找得到翻譯器的組件就當作它在執行，
/// 沒載入外掛時建立角色會丟例外、卡片載入不了。KKAPI 載入時把它的翻譯函式換成「沒有譯文」。
/// </summary>
internal static class StubTranslation
{
    private const string TypeName = "KKAPI.Utilities.TranslationHelper";
    private static readonly string[] Methods = { "TryTranslate", "TranslateAsync" };

    private static ManualLogSource _log;

    /// <summary>在 KKAPI 載入前呼叫。安裝的 KKAPI 和預期的不一樣時回傳 false，這時翻譯外掛要照常載入。</summary>
    public static bool Prepare(ManualLogSource log)
    {
        _log = log;
        try
        {
            var file = Directory.GetFiles(Paths.PluginPath, "KKAPI.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (file == null) return false;
            using (var assembly = AssemblyDefinition.ReadAssembly(file))
            {
                var type = assembly.MainModule.GetType(TypeName);
                if (type == null) return false;
                var tryTranslate = type.Methods.Where(m => m.Name == Methods[0]).ToList();
                if (tryTranslate.Count != 1 || tryTranslate[0].Parameters.Count != 2 || tryTranslate[0].ReturnType.Name != "Boolean") return false;
                var translateAsync = type.Methods.Where(m => m.Name == Methods[1]).ToList();
                if (translateAsync.Count != 1 || translateAsync[0].ReturnType.Name != "Void") return false;
            }
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            return true;
        }
        catch (Exception ex)
        {
            _log.LogWarning("Cannot check KKAPI: " + ex.Message);
            return false;
        }
    }

    private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs e)
    {
        if (e.LoadedAssembly.GetName().Name != "KKAPI") return;
        AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
        try
        {
            var type = e.LoadedAssembly.GetType(TypeName, true);
            var harmony = new Harmony("kk_cardmanager.renderpatcher.translation");
            harmony.Patch(AccessTools.Method(type, Methods[0]), prefix: Prefix(nameof(TryTranslate)));
            harmony.Patch(AccessTools.Method(type, Methods[1]), prefix: Prefix(nameof(TranslateAsync)));
        }
        catch (Exception ex)
        {
            _log.LogError("Cannot stub KKAPI translation, cards may fail to load: " + ex);
        }
    }

    private static HarmonyMethod Prefix(string name) =>
        new HarmonyMethod(typeof(StubTranslation).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

    private static bool TryTranslate(ref bool __result, ref string __1)
    {
        __result = false;
        __1 = null;
        return false;
    }

    private static bool TranslateAsync() => false;
}
