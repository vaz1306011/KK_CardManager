using System.IO;
using KK_CardManager.Core;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 排給背景遊戲畫預覽的工作：只畫目前在看的卡，切換時取消其他工作，已經畫好的服裝留著接著畫。
/// 測試時工作資料夾是暫存資料夾（見 AppData）。
/// </summary>
[Collection(nameof(OutfitQueueTests))]
public sealed class OutfitQueueTests : IDisposable
{
    private readonly string _out = Path.Combine(Path.GetTempPath(), "KK_CardManager.Tests", "queue-" + Guid.NewGuid().ToString("N"));

    public OutfitQueueTests() => Clear();

    public void Dispose()
    {
        Clear();
        if (Directory.Exists(_out)) Directory.Delete(_out, true);
    }

    private static void Clear()
    {
        if (Directory.Exists(OutfitRenders.QueueDir)) Directory.Delete(OutfitRenders.QueueDir, true);
    }

    private string Out(string name)
    {
        var dir = Path.Combine(_out, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static List<string> Jobs() => Directory.GetFiles(OutfitRenders.QueueDir, "*.job").Select(File.ReadAllText).ToList();

    /// <summary>照外掛的方式標示正在畫哪張卡。</summary>
    private static void Rendering(string outDir) => File.WriteAllText(Path.Combine(OutfitRenders.QueueDir, "current.txt"), outDir);

    [Fact]
    public void 切到別張卡時取消還沒開始的工作()
    {
        var a = Out("a");
        var b = Out("b");
        OutfitRenders.Enqueue("a.png", a);
        OutfitRenders.Enqueue("b.png", b);
        Assert.Equal([$"b.png\t{b}\n"], Jobs());
    }

    [Fact]
    public void 畫到一半的卡再排時留著已經畫好的服裝_只清掉結果檔()
    {
        var a = Out("a");
        File.WriteAllText(Path.Combine(a, "0.png"), "");
        File.WriteAllText(Path.Combine(a, "1.png"), "");
        File.WriteAllText(Path.Combine(a, "error.txt"), "");
        OutfitRenders.Enqueue("a.png", a);
        Assert.Equal(["0.png", "1.png"], Directory.GetFiles(a).Select(Path.GetFileName).Order());
        Assert.Single(Jobs());
    }

    [Fact]
    public void 重畫時清掉全部並告訴外掛()
    {
        var a = Out("a");
        File.WriteAllText(Path.Combine(a, "0.png"), "");
        File.WriteAllText(Path.Combine(a, "done.txt"), "");
        OutfitRenders.Enqueue("a.png", a, force: true);
        Assert.Empty(Directory.GetFiles(a));
        Assert.Equal([$"a.png\t{a}\tforce\n"], Jobs());
    }

    [Fact]
    public void 正在畫的卡不重複排_但其他工作還是取消()
    {
        var a = Out("a");
        var b = Out("b");
        OutfitRenders.Enqueue("a.png", a);
        File.Delete(Directory.GetFiles(OutfitRenders.QueueDir, "*.job")[0]); // 外掛拿走工作開始畫
        Rendering(a);
        Assert.Equal(a, OutfitRenders.Current());

        // 切到 B 又馬上切回 A：B 的工作要取消，A 繼續畫
        OutfitRenders.Enqueue("b.png", b);
        OutfitRenders.Enqueue("a.png", a);
        Assert.Empty(Jobs());

        // 正在畫的卡要重畫時還是要排
        OutfitRenders.Enqueue("a.png", a, force: true);
        Assert.Single(Jobs());
    }

    [Fact]
    public void 正在畫別張卡時排新的工作讓外掛停下來改畫()
    {
        var a = Out("a");
        var b = Out("b");
        Directory.CreateDirectory(OutfitRenders.QueueDir);
        Rendering(a);
        OutfitRenders.Enqueue("b.png", b);
        Assert.Equal([$"b.png\t{b}\n"], Jobs());
    }
}
