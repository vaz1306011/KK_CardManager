using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 遊戲預覽開關和背景遊戲狀態。用假的狀態檔當作背景遊戲，不會啟動任何程式。
/// 測試時工作資料夾是暫存資料夾（見 AppData）。
/// </summary>
// 服裝視窗的測試也會用到同一個工作資料夾和開關，不能同時跑
[Collection(KK_CardManager.Tests.Ui.UiCollection.Name)]
public sealed class GamePreviewTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public GamePreviewTests()
    {
        Clear();
        Directory.CreateDirectory(Path.Combine(_tmp["game"], "BepInEx", "plugins"));
        OutfitRenders.InstallPlugin(_tmp["game"]);
    }

    public void Dispose()
    {
        GamePreview.TurnOff();
        Clear();
        _tmp.Dispose();
    }

    private static void Clear()
    {
        if (Directory.Exists(OutfitRenders.QueueDir)) Directory.Delete(OutfitRenders.QueueDir, true);
    }

    private static string Queue(string name) => Path.Combine(OutfitRenders.QueueDir, name);

    private static void Studio(string state)
    {
        Directory.CreateDirectory(OutfitRenders.QueueDir);
        File.WriteAllText(Queue("status.txt"), state + "\n" + DateTime.UtcNow.Ticks);
    }

    [Fact]
    public void 沒有CharaStudio時啟動不了並記下原因()
    {
        Assert.False(GamePreview.TurnOn(_tmp["game"]));
        Assert.False(GamePreview.IsOn);
        Assert.Equal(GamePreviewState.Failed, GamePreview.Poll());
        Assert.Contains("CharaStudio", GamePreview.Error);
    }

    [Fact]
    public void 背景遊戲開著時直接沿用並顯示它的狀態()
    {
        Studio("ready");
        int changed = 0;
        void Count() => changed++;
        GamePreview.Changed += Count;
        try
        {
            Assert.True(GamePreview.TurnOn(_tmp["game"]));
            Assert.True(GamePreview.TurnOn(_tmp["game"])); // 已經開著
            Assert.Equal(1, changed);
            Assert.Equal(GamePreviewState.Ready, GamePreview.Poll());
            Studio("busy");
            Assert.Equal(GamePreviewState.Busy, GamePreview.Poll());
            Studio("loading");
            Assert.Equal(GamePreviewState.Loading, GamePreview.Poll());

            GamePreview.TurnOff();
            Assert.Equal(2, changed);
            Assert.Equal(GamePreviewState.Off, GamePreview.Poll());
            Assert.True(File.Exists(Queue("quit")));

            // 遊戲還沒看到關閉要求就又打開：取消關閉，繼續用
            Assert.True(GamePreview.TurnOn(_tmp["game"]));
            Assert.False(File.Exists(Queue("quit")));
        }
        finally
        {
            GamePreview.Changed -= Count;
        }
    }

    [Fact]
    public void 背景遊戲不見了就關掉開關()
    {
        Studio("ready");
        Assert.True(GamePreview.TurnOn(_tmp["game"]));
        File.Delete(Queue("status.txt"));
        // 剛啟動時還沒有狀態不算
        Assert.Equal(GamePreviewState.Loading, GamePreview.Poll(GamePreview.Started.AddSeconds(5)));
        Assert.Equal(GamePreviewState.Closed, GamePreview.Poll(GamePreview.Started.AddSeconds(11)));
        Assert.False(GamePreview.IsOn);
        Assert.Equal(GamePreviewState.Closed, GamePreview.Poll());
    }

    [Fact]
    public void 開關預設是開的()
    {
        Assert.True(new Settings().GamePreviewEnabled);
    }
}
