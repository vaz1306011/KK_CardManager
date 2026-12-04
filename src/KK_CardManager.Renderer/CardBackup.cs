using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;

namespace KK_CardManager.Renderer;

/// <summary>
/// 遊戲覆寫或刪除卡片前，先把原本的檔案備份到 KK_CardManager 的資料夾，
/// KK_CardManager 的歷史紀錄才能復原在遊戲裡做的修改。
///
/// 遊戲存卡是直接覆寫原檔（同一個實體檔案，所有硬連結一起變），改完之後就拿不回原本的內容，
/// 所以要在覆寫前備份：攔截存角色卡、服裝卡、場景的方法，以及刪除檔案（只處理 .png）。
/// 每個備份是「時間-編號.png」加上記著原本完整路徑的「時間-編號.txt」。
/// 只會複製檔案，不會改動遊戲的行為；備份失敗也不影響存檔。
/// </summary>
[BepInPlugin(Guid, "KK_CardManager Card Backup", OutfitRenderer.Version)]
[BepInProcess("Koikatu")]
[BepInProcess("Koikatsu Party")]
[BepInProcess("KoikatuVR")]
[BepInProcess("Koikatsu Party VR")]
[BepInProcess("CharaStudio")]
public sealed class CardBackup : BaseUnityPlugin
{
    public const string Guid = "kk_cardmanager.cardbackup";

    /// <summary>最多留幾個備份；KK_CardManager 用到的會搬走，太多時刪掉最舊的。</summary>
    private const int MaxBackups = 200;

    private static string _dir;
    private static int _counter;

    private void Awake()
    {
        _dir = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KK_CardManager"), "game-backups");
        var harmony = new Harmony(Guid);
        Patch(harmony, typeof(File).GetMethod("Delete", new[] { typeof(string) }), nameof(BeforeDelete));
        Patch(harmony, AccessTools.Method(typeof(ChaFileControl), "SaveCharaFile", new[] { typeof(string), typeof(byte), typeof(bool) }),
            nameof(BeforeSaveChara));
        Patch(harmony, AccessTools.Method(typeof(ChaFileCoordinate), "SaveFile", new[] { typeof(string) }), nameof(BeforeSave));
        Patch(harmony, AccessTools.Method(AccessTools.TypeByName("Studio.SceneInfo"), "Save", new[] { typeof(string) }), nameof(BeforeSave));
    }

    private void Patch(Harmony harmony, MethodInfo target, string prefix)
    {
        if (target == null)
        {
            Logger.LogWarning("找不到要攔截的方法：" + prefix);
            return;
        }
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(CardBackup).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)));
        }
        catch (Exception ex)
        {
            Logger.LogWarning("無法攔截 " + target.Name + "：" + ex.Message);
        }
    }

    private static void BeforeDelete(string path) => Backup(path);

    private static void BeforeSave(string __0) => Backup(__0);

    private static void BeforeSaveChara(ChaFileControl __instance, string filename, byte sex, bool newFile)
    {
        string path;
        try { path = __instance.ConvertCharaFilePath(filename, sex, newFile); }
        catch (Exception) { return; }
        Backup(path);
    }

    [ThreadStatic] private static bool _busy;

    internal static void Backup(string path)
    {
        // 自己刪舊備份時也會經過 File.Delete，不要再備份一次
        if (_busy) return;
        _busy = true;
        try
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return;
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) || full.StartsWith(_dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
            var name = DateTime.UtcNow.Ticks + "-" + System.Threading.Interlocked.Increment(ref _counter);
            var png = Path.Combine(_dir, name + ".png");
            File.Copy(full, png, true);
            File.SetAttributes(png, FileAttributes.Normal);
            // 路徑最後寫，KK_CardManager 看到 txt 時 png 已經複製好了
            File.WriteAllText(Path.Combine(_dir, name + ".txt"), full);
            Prune();
        }
        catch (Exception)
        {
            // 備份失敗也不能影響遊戲存檔
        }
        finally
        {
            _busy = false;
        }
    }

    private static void Prune()
    {
        var files = Directory.GetFiles(_dir, "*.png");
        if (files.Length <= MaxBackups) return;
        foreach (var f in files.OrderBy(f => f, StringComparer.Ordinal).Take(files.Length - MaxBackups))
        {
            try
            {
                File.Delete(Path.ChangeExtension(f, ".txt"));
                File.Delete(f);
            }
            catch (Exception)
            {
            }
        }
    }
}
