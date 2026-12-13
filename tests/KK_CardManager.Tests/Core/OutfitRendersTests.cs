using System.IO;
using System.IO.MemoryMappedFiles;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>遊戲外掛的安裝。</summary>
public sealed class OutfitRendersTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private string Plugins => _tmp[@"game\BepInEx\plugins"];
    private string Patchers => _tmp[@"game\BepInEx\patchers"];

    [Fact]
    public void 清理時刪掉舊畫法版本的預覽圖_留下目前版本的()
    {
        var card = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻"));
        var current = Directory.CreateDirectory(OutfitRenders.OutputDir(card)).FullName;
        File.WriteAllBytes(Path.Combine(current, "0.png"), Png(2));
        var cache = Path.GetDirectoryName(current)!;
        var hash = Path.GetFileName(current).Split('-')[0];
        var noSuffix = Directory.CreateDirectory(Path.Combine(cache, hash)).FullName;
        var older = Directory.CreateDirectory(Path.Combine(cache, hash + "-1")).FullName;
        File.WriteAllBytes(Path.Combine(older, "0.png"), Png(2));

        OutfitRenders.CleanupOldRenders();

        Assert.True(File.Exists(Path.Combine(current, "0.png")));
        Assert.False(Directory.Exists(noSuffix));
        Assert.False(Directory.Exists(older));
    }

    [Fact]
    public void 重複讀預覽圖時只重讀改過的檔案()
    {
        var dir = Directory.CreateDirectory(_tmp["renders"]).FullName;
        var file = Path.Combine(dir, "0.png");
        File.WriteAllBytes(file, Png(2));
        var loaded = new Dictionary<string, (DateTime Time, BitmapSource Image)>();
        var first = OutfitRenders.LoadImages(dir, loaded)[0];
        Assert.Same(first, OutfitRenders.LoadImages(dir, loaded)[0]);

        File.WriteAllBytes(file, Png(3));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(3, OutfitRenders.LoadImages(dir, loaded)[0].PixelWidth);
    }

    private static byte[] Png(int size)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, new byte[size * size * 4], size * 4)));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public void 沒有BepInEx時不安裝()
    {
        Assert.Throws<DirectoryNotFoundException>(() => OutfitRenders.InstallPlugin(_tmp["game"]));
    }

    [Fact]
    public void 安裝和更新外掛()
    {
        Directory.CreateDirectory(Plugins);
        Assert.False(OutfitRenders.IsPluginInstalled(_tmp["game"]));
        OutfitRenders.InstallPlugin(_tmp["game"]);
        Assert.True(OutfitRenders.IsPluginInstalled(_tmp["game"]));

        File.WriteAllText(OutfitRenders.PluginPath(_tmp["game"]), "舊版");
        Assert.False(OutfitRenders.IsPluginInstalled(_tmp["game"]));
        OutfitRenders.InstallPlugin(_tmp["game"]);
        Assert.True(OutfitRenders.IsPluginInstalled(_tmp["game"]));
        Assert.Equal([OutfitRenders.PluginFileName], Directory.GetFiles(Plugins).Select(Path.GetFileName));
        Assert.Equal([OutfitRenders.PatcherFileName], Directory.GetFiles(Patchers).Select(Path.GetFileName));
    }

    [Fact]
    public void 只缺patcher時也算沒裝好()
    {
        Directory.CreateDirectory(Plugins);
        OutfitRenders.InstallPlugin(_tmp["game"]);
        File.Delete(OutfitRenders.PatcherPath(_tmp["game"]));
        Assert.False(OutfitRenders.IsPluginInstalled(_tmp["game"]));
        OutfitRenders.InstallPlugin(_tmp["game"]);
        Assert.True(OutfitRenders.IsPluginInstalled(_tmp["game"]));
    }

    [Fact]
    public void 遊戲開著載入了舊版時先改名再放新的_下次安裝時刪掉舊檔()
    {
        Directory.CreateDirectory(Plugins);
        var path = OutfitRenders.PluginPath(_tmp["game"]);
        File.WriteAllText(path, "舊版");
        // 像遊戲載入 dll 一樣對應到記憶體：不能刪也不能覆寫，但可以改名
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var map = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
        var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        stream.Dispose();
        try
        {
            OutfitRenders.InstallPlugin(_tmp["game"]);
            Assert.True(OutfitRenders.IsPluginInstalled(_tmp["game"]));
            // Windows 視對應方式可能直接刪掉或只能改名，兩種都要能裝好
            Assert.True(Directory.GetFiles(Plugins, "*.old").Length <= 1);
            Assert.Empty(Directory.GetFiles(Plugins, "*.tmp"));
        }
        finally
        {
            view.Dispose();
            map.Dispose();
        }
        File.WriteAllText(path + ".0123.old", "更舊的");
        OutfitRenders.InstallPlugin(_tmp["game"]);
        Assert.Empty(Directory.GetFiles(Plugins, "*.old"));
        Assert.True(OutfitRenders.IsPluginInstalled(_tmp["game"]));
    }
}
