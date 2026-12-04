using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>遊戲清單裡的一件衣服。</summary>
/// <param name="Kind">清單的 Kind 欄；上衣 1 是水手服、2 是制服外套，會另外用到三個零件。</param>
/// <param name="ModPath">模組衣服所在的 zipmod；原版衣服為 null。</param>
public sealed record ClothesItem(string Name, int Kind, string? ThumbAB, string? ThumbTex, string? ModPath);

/// <summary>
/// 衣服的名稱和選單縮圖：原版衣服讀遊戲 abdata/list/characustom 的清單，模組衣服讀 zipmod 裡的 CSV；
/// 縮圖從對應的 Unity 資源包（原版在 abdata，模組在 zipmod 裡）解出來。
/// 讀過的清單、資源包和縮圖都留在記憶體；不是執行緒安全的，同一時間只能在一個執行緒使用。
/// </summary>
public sealed class ClothesCatalog(string gameRoot) : IDisposable
{
    /// <summary>服裝檢視用到的清單類別：衣服 105～112、水手服零件 200～202、外套零件 210～212。</summary>
    private static bool IsClothesCategory(int c) => c is >= 105 and <= 112 or >= 200 and <= 202 or >= 210 and <= 212;

    private readonly string _abdata = Path.Combine(gameRoot, "abdata");
    private readonly AssetsManager _am = new();
    private Dictionary<(int, int), ClothesItem>? _vanilla;
    private Dictionary<string, InstalledMod>? _installed;
    private readonly Dictionary<string, Dictionary<(int, int), ClothesItem>> _mods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)>?> _bundles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapSource?> _thumbs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>找衣服；找不到（缺少模組、清單裡沒有這個編號）時傳回 null。</summary>
    public ClothesItem? Find(OutfitPart part)
    {
        if (part.ModGuid == null)
        {
            _vanilla ??= LoadVanilla();
            return _vanilla.GetValueOrDefault((part.Category, part.Id));
        }
        if (!_mods.TryGetValue(part.ModGuid, out var items))
        {
            _installed ??= ScanMods();
            items = _installed.TryGetValue(part.ModGuid, out var mod) ? LoadModLists(mod.Path) : [];
            _mods[part.ModGuid] = items;
        }
        return items.GetValueOrDefault((part.Category, part.Id));
    }

    /// <summary>遊戲已安裝的模組；沒有 mods 資料夾時當成沒有模組（衣服顯示成缺少模組，而不是整個讀取失敗）。</summary>
    private Dictionary<string, InstalledMod> ScanMods()
    {
        try
        {
            return ModIndex.Scan(gameRoot);
        }
        catch (DirectoryNotFoundException)
        {
            return new Dictionary<string, InstalledMod>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>模組是否已安裝（要先呼叫過 Find 才會掃描 mods 資料夾）。</summary>
    public bool IsInstalled(string guid) => _installed?.ContainsKey(guid) == true;

    /// <summary>衣服的選單縮圖（已 Freeze，可交給 UI 執行緒）；沒有縮圖或讀不到時傳回 null。</summary>
    public BitmapSource? Thumbnail(ClothesItem item)
    {
        if (string.IsNullOrEmpty(item.ThumbAB) || string.IsNullOrEmpty(item.ThumbTex) || item.ThumbAB == "0") return null;
        var key = $"{item.ModPath}|{item.ThumbAB}|{item.ThumbTex}";
        if (_thumbs.TryGetValue(key, out var cached)) return cached;
        BitmapSource? bmp = null;
        try
        {
            // 模組的縮圖通常在 zipmod 裡（資源包，或 Sideloader 支援的同名資料夾裡的 PNG）；
            // 沒有的話可能是借用遊戲原本的資源包
            if (item.ModPath != null) bmp = LoosePng(item.ModPath, item.ThumbAB, item.ThumbTex);
            if (bmp == null)
            {
                var assets = item.ModPath != null ? OpenBundle(item.ModPath, item.ThumbAB) : null;
                if (assets == null || !assets.ContainsKey(item.ThumbTex)) assets = OpenBundle(null, item.ThumbAB);
                if (assets != null && assets.TryGetValue(item.ThumbTex, out var tex)) bmp = Decode(tex.File, tex.Info);
            }
        }
        catch (Exception)
        {
            // 縮圖讀不到就不顯示
        }
        _thumbs[key] = bmp;
        return bmp;
    }

    public void Dispose() => _am.UnloadAll(true);

    #region 清單

    /// <summary>讀遊戲 abdata/list/characustom 裡所有的清單資源包（ChaListData）。</summary>
    private Dictionary<(int, int), ClothesItem> LoadVanilla()
    {
        var items = new Dictionary<(int, int), ClothesItem>();
        var folder = Path.Combine(_abdata, "list", "characustom");
        if (!Directory.Exists(folder)) return items;
        foreach (var file in Directory.EnumerateFiles(folder, "*.unity3d").Order(StringComparer.OrdinalIgnoreCase))
        {
            var am = new AssetsManager();
            try
            {
                var bundle = am.LoadBundleFile(file, true);
                var assets = am.LoadAssetsFileFromBundle(bundle, 0, false);
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.TextAsset))
                {
                    var bytes = am.GetBaseField(assets, info)["m_Script"].AsByteArray;
                    try
                    {
                        ReadListData(bytes, items);
                    }
                    catch (Exception)
                    {
                        // 不是清單或格式不對
                    }
                }
            }
            catch (Exception)
            {
                // 讀不了的資源包略過
            }
            finally
            {
                am.UnloadAll(true);
            }
        }
        return items;
    }

    /// <summary>ChaListData：{ categoryNo, lstKey: [欄位名稱], dictList: { 編號: [各欄的值] } }。</summary>
    private static void ReadListData(byte[] bytes, Dictionary<(int, int), ClothesItem> items)
    {
        var r = new MessagePackReader(bytes);
        int n = r.ReadMapHeader();
        int category = -1;
        List<string>? keys = null;
        for (int i = 0; i < n; i++)
        {
            switch (r.ReadString())
            {
                case "categoryNo":
                    category = r.ReadInt32();
                    break;
                case "lstKey":
                    int kc = r.ReadArrayHeader();
                    keys = new List<string>(kc);
                    for (int k = 0; k < kc; k++) keys.Add(r.ReadString() ?? "");
                    break;
                case "dictList" when keys != null && IsClothesCategory(category):
                    int rows = r.ReadMapHeader();
                    for (int k = 0; k < rows; k++)
                    {
                        int id = r.ReadInt32();
                        int vc = r.ReadArrayHeader();
                        var values = new string[vc];
                        for (int v = 0; v < vc; v++) values[v] = r.ReadString() ?? "";
                        items[(category, id)] = MakeItem(keys, values, null);
                    }
                    break;
                default:
                    // dictList 通常在 lstKey 後面；不是衣服的清單直接略過
                    if (category >= 0 && !IsClothesCategory(category)) return;
                    r.Skip();
                    break;
            }
        }
    }

    /// <summary>
    /// zipmod 裡 abdata/list/characustom 的 CSV：第一行是類別，接著發布編號、清單路徑，
    /// 然後是欄位名稱（ID,Kind,…）和每件衣服一行。
    /// </summary>
    internal static Dictionary<(int, int), ClothesItem> LoadModLists(string zipPath)
    {
        var items = new Dictionary<(int, int), ClothesItem>();
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                    || !entry.FullName.Replace('\\', '/').Contains("list/characustom/", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var reader = new StreamReader(entry.Open());
                var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                if (lines.Count < 2 || !int.TryParse(lines[0].Split(',')[0].Trim(), out int category) || !IsClothesCategory(category))
                    continue;
                int header = lines.FindIndex(l => l.StartsWith("ID,", StringComparison.OrdinalIgnoreCase));
                if (header < 0) continue;
                var keys = lines[header].Split(',').Select(k => k.Trim()).ToList();
                foreach (var line in lines.Skip(header + 1))
                {
                    var values = line.Split(',');
                    if (values.Length < 2 || !int.TryParse(values[0].Trim(), out int id)) continue;
                    items[(category, id)] = MakeItem(keys, values, zipPath);
                }
            }
        }
        catch (Exception)
        {
            // zipmod 讀不了就當成沒有清單
        }
        return items;
    }

    private static ClothesItem MakeItem(List<string> keys, string[] values, string? modPath)
    {
        string? Get(string key)
        {
            int i = keys.FindIndex(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i < values.Length ? values[i].Trim() : null;
        }
        int.TryParse(Get("Kind"), out int kind);
        return new ClothesItem(Get("Name") ?? "", kind, Get("ThumbAB"), Get("ThumbTex"), modPath);
    }

    #endregion

    #region 縮圖

    /// <summary>
    /// 開啟資源包，傳回裡面 Texture2D 的名稱對照。zipPath 為 null 時從遊戲 abdata 讀，
    /// 否則從 zipmod 的 abdata 讀；找不到時傳回 null。
    /// </summary>
    private Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)>? OpenBundle(string? zipPath, string assetBundle)
    {
        var ab = assetBundle.Replace('\\', '/').TrimStart('/');
        var key = $"{zipPath}|{ab}";
        if (_bundles.TryGetValue(key, out var cached)) return cached;
        Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)>? result = null;
        try
        {
            BundleFileInstance? bundle = null;
            if (zipPath == null)
            {
                var file = Path.Combine(_abdata, ab.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file)) bundle = _am.LoadBundleFile(file, true);
            }
            else
            {
                using var zip = ZipFile.OpenRead(zipPath);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("abdata/" + ab, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    var ms = new MemoryStream();
                    using (var s = entry.Open()) s.CopyTo(ms);
                    ms.Position = 0;
                    bundle = _am.LoadBundleFile(ms, key, true);
                }
            }
            if (bundle != null)
            {
                result = new Dictionary<string, (AssetsFileInstance File, AssetFileInfo Info)>(StringComparer.OrdinalIgnoreCase);
                var assets = _am.LoadAssetsFileFromBundle(bundle, 0, false);
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Texture2D))
                {
                    // Texture2D 的第一個欄位是 m_Name，只讀名稱不用解開整張圖
                    var reader = assets.file.Reader;
                    reader.Position = info.GetAbsoluteByteOffset(assets.file);
                    result.TryAdd(reader.ReadCountStringInt32(), (assets, info));
                }
            }
        }
        catch (Exception)
        {
            result = null;
        }
        _bundles[key] = result;
        return result;
    }

    /// <summary>
    /// Sideloader 允許把圖片直接放成 PNG：資源包 chara/thumb/xxx.unity3d 裡的 tex，
    /// 可以是 zipmod 裡的 abdata/chara/thumb/xxx/tex.png。
    /// </summary>
    private static BitmapSource? LoosePng(string zipPath, string assetBundle, string texture)
    {
        var ab = assetBundle.Replace('\\', '/').TrimStart('/');
        if (ab.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase)) ab = ab[..^".unity3d".Length];
        var name = $"abdata/{ab}/{texture}.png";
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;
        var ms = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(ms);
        ms.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    /// <summary>解開 Texture2D 成 BGRA 點陣圖；Unity 的圖是由下往上存的，要上下翻轉。</summary>
    private BitmapSource? Decode(AssetsFileInstance assets, AssetFileInfo info)
    {
        var tex = TextureFile.ReadTextureFile(_am.GetBaseField(assets, info));
        tex.FillPictureData(assets);
        var data = tex.DecodeTextureRaw(tex.pictureData);
        int w = tex.m_Width, h = tex.m_Height, stride = w * 4;
        if (data == null || w <= 0 || h <= 0 || data.Length < stride * h) return null;
        var flipped = new byte[stride * h];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(data, y * stride, flipped, (h - 1 - y) * stride, stride);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, flipped, stride);
        bmp.Freeze();
        return bmp;
    }

    #endregion
}
