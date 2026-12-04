using System.IO;
using System.IO.MemoryMappedFiles;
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
