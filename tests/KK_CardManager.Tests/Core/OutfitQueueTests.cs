using System.IO;
using KK_CardManager.Core;

namespace KK_CardManager.Tests.Core;

/// <summary>
/// 排給背景遊戲畫預覽的工作：每張卡一個，最近排的先畫，已經畫好的服裝留著接著畫，關掉視窗時取消那張卡。
/// 測試時工作資料夾是暫存資料夾（見 AppData）。
/// </summary>
// 服裝視窗的測試也會用到同一個工作資料夾，不能同時跑
[Collection(KK_CardManager.Tests.Ui.UiCollection.Name)]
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

    private static string JobOf(string outDir) =>
        Directory.GetFiles(OutfitRenders.QueueDir, "*.job").Single(f => File.ReadAllText(f).Contains(outDir));

    [Fact]
    public void 每張卡一個工作_開著好幾個視窗時都會畫()
    {
        var a = Out("a");
        var b = Out("b");
        OutfitRenders.Enqueue("a.png", a);
        OutfitRenders.Enqueue("b.png", b);
        Assert.Equal([$"a.png\t{a}\n", $"b.png\t{b}\n"], Jobs().Order());
    }

    [Fact]
    public void 再排一次同一張卡時取代原本的工作並排到最新_外掛會先畫它()
    {
        var a = Out("a");
        var b = Out("b");
        OutfitRenders.Enqueue("a.png", a);
        File.SetLastWriteTimeUtc(JobOf(a), DateTime.UtcNow.AddMinutes(-1));
        OutfitRenders.Enqueue("b.png", b);
        OutfitRenders.Enqueue("a.png", a);
        Assert.Equal(2, Jobs().Count);
        Assert.True(File.GetLastWriteTimeUtc(JobOf(a)) >= File.GetLastWriteTimeUtc(JobOf(b)));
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
    public void 關掉視窗時只取消那張卡()
    {
        var a = Out("a");
        var b = Out("b");
        OutfitRenders.Enqueue("a.png", a);
        OutfitRenders.Enqueue("b.png", b);
        OutfitRenders.Cancel(a);
        OutfitRenders.Cancel(Out("沒有排過"));
        Assert.Equal([$"b.png\t{b}\n"], Jobs());
    }

    [Fact]
    public void 重新啟動遊戲前清掉上次留下的工作和正在畫的記號()
    {
        var a = Out("a");
        OutfitRenders.Enqueue("a.png", a);
        Rendering(a);
        Assert.Equal(a, OutfitRenders.Current());
        OutfitRenders.ClearQueue();
        Assert.Empty(Jobs());
        Assert.Null(OutfitRenders.Current());
    }
}
