using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;
using static KK_CardManager.Tests.Ui.DialogHelpers;

namespace KK_CardManager.Tests.Ui;

/// <summary>服裝視窗和看大圖視窗：像獨立的視窗一樣開啟，不會當掉或卡住。</summary>
[Collection(UiCollection.Name)]
public sealed class OutfitWindowTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private static void AssertIndependent(DialogReport r)
    {
        Assert.Empty(r.Errors);
        Assert.True(r.OwnerEnabled, "視窗開著時主視窗被停用了，不能操作");
        Assert.True(r.NativeOwnerCleared, "視窗開啟後仍被主視窗擁有，會一直蓋在主視窗上面");
        Assert.True(r.ShowInTaskbar, "視窗沒有顯示在工作列，被蓋住時找不回來");
    }

    [Fact]
    public async Task 服裝視窗讀卡片()
    {
        var card = _tmp.Write("a.png", FakeCard.Chara("春野", "櫻", coordinate: FakeCard.Coordinate([1], [2], [3], [4], [5], [6], [7])));
        string? summary = null;
        // 遊戲資料夾是空的：衣服都找不到，但要能正常列出
        var r = await UiThread.OpenDialog(
            owner =>
            {
                var w = new OutfitWindow(_tmp["game"]).Floating(owner);
                w.Show();
                _ = w.ShowCard("春野 櫻", card);
            },
            dlg => dlg.Dispatcher.BeginInvoke(async () =>
            {
                // 讀卡片在背景執行緒，等它讀完
                for (int i = 0; i < 100 && ((OutfitWindow)dlg).SummaryText.Text.StartsWith("讀取"); i++) await Task.Delay(50);
                summary = ((OutfitWindow)dlg).SummaryText.Text;
                dlg.Close();
            }));
        AssertIndependent(r);
        Assert.Equal(typeof(OutfitWindow), r.DialogType);
        Assert.StartsWith("共 7 套服裝", summary);
    }

    [Fact]
    public async Task 看大圖視窗左右切換()
    {
        var images = Enumerable.Range(0, 3).Select(i => ($"{i + 1}. 套", Bitmap())).ToList();
        var titles = new List<string>();
        var r = await UiThread.OpenDialog(
            owner => new ImageViewerWindow("卡片", images, 0).Floating(owner).Show(),
            dlg =>
            {
                titles.Add(dlg.Title);
                Press(dlg, Key.Right);
                titles.Add(dlg.Title);
                Press(dlg, Key.Left);
                Press(dlg, Key.Left); // 第一張再往前是最後一張
                titles.Add(dlg.Title);
                Press(dlg, Key.Escape);
            });
        AssertIndependent(r);
        Assert.Equal(["卡片 - 1. 套（1 / 3）", "卡片 - 2. 套（2 / 3）", "卡片 - 3. 套（3 / 3）"], titles);
    }

    /// <summary>7 套服裝的卡，第 n 套的上衣編號是 n + 1。</summary>
    private string Card(string name) => _tmp.Write(name, FakeCard.Chara("春野", "櫻",
        coordinate: FakeCard.Coordinate(Enumerable.Range(0, 7).Select(i => new[] { i + 1, 0, 0, 0, 0, 0, 0, 0, 0 }).ToArray()),
        status: FakeCard.Status(0)));

    private static int FirstTop(string card) => CardOutfits.Read(card)[0].Parts[0].Id;

    /// <summary>
    /// 開服裝視窗顯示 <paramref name="card"/>，讀完後執行 <paramref name="test"/>（在 UI 執行緒上，可以 await），
    /// 結束後關閉視窗。test 裡的例外會讓測試失敗。
    /// </summary>
    private async Task WithOutfitWindow(string card, Action<string, IReadOnlyList<int>> applyOrder, Func<OutfitWindow, Task> test)
    {
        Exception? error = null;
        var r = await UiThread.OpenDialog(
            owner =>
            {
                var w = new OutfitWindow(_tmp["game"]) { ApplyOrder = applyOrder }.Floating(owner);
                w.Show();
                _ = w.ShowCard("春野 櫻", card);
            },
            dlg => dlg.Dispatcher.BeginInvoke(async () =>
            {
                var w = (OutfitWindow)dlg;
                try
                {
                    await WaitUntil(() => w.Outfits.Count > 0);
                    await test(w);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    foreach (var d in Application.Current.Windows.OfType<Dialog>().ToList()) d.Close();
                    if (w.IsVisible) w.Close();
                    if (w.IsVisible) await AnswerDialog("否");
                }
            }));
        Assert.Empty(r.Errors);
        if (error != null) throw new Xunit.Sdk.XunitException("UI 操作失敗：" + error);
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public async Task 交換後按套用順序寫入卡片()
    {
        var card = Card("a.png");
        await WithOutfitWindow(card, (p, o) => OutfitReorder.ApplyToFile(p, o), async w =>
        {
            Assert.False(w.ApplyOrderButton.IsEnabled);
            w.Swap(w.Outfits[0], 3);
            Assert.True(w.ApplyOrderButton.IsEnabled);
            Assert.Equal("1. 校服（校內）", w.Outfits[0].Title);
            Assert.Equal("原本在第 4 套「泳裝」", w.Outfits[0].MovedFrom);
            Assert.Null(w.Outfits[1].MovedFrom);

            Click(w.ApplyOrderButton);
            await AnswerDialog("確定");
            await WaitUntil(() => !w.IsReordered && FirstTop(card) == 4);
            // 重新讀取後是卡片新的順序，沒有搬動的標示
            await WaitUntil(() => w.Outfits.Count == 7 && w.Outfits[0].Parts.Count > 0 && w.Outfits[0].MovedFrom == null);
        });
        Assert.Equal(4, FirstTop(card));
    }

    [Fact]
    public async Task 還原順序不寫入()
    {
        var card = Card("a.png");
        var original = File.ReadAllBytes(card);
        await WithOutfitWindow(card, (p, o) => OutfitReorder.ApplyToFile(p, o), w =>
        {
            w.Swap(w.Outfits[0], 3);
            Click(w.ResetOrderButton);
            Assert.False(w.IsReordered);
            Assert.Equal(Enumerable.Range(0, 7), w.Outfits.Select(o => o.Index));
            return Task.CompletedTask;
        });
        Assert.Equal(original, File.ReadAllBytes(card));
    }

    [Fact]
    public async Task 關閉視窗時取消這張卡還沒畫完的預覽工作()
    {
        var card = Card("a.png");
        var other = _tmp.Write("b.png", FakeCard.Chara("別", "人")); // 內容不同，預覽圖資料夾才不同
        var outDir = OutfitRenders.OutputDir(card);
        var otherDir = OutfitRenders.OutputDir(other);
        try
        {
            await WithOutfitWindow(card, (_, _) => { }, w =>
            {
                Assert.Equal(card, w.CardPath);
                OutfitRenders.Enqueue(card, outDir);
                OutfitRenders.Enqueue(other, otherDir); // 別的視窗的卡
                return Task.CompletedTask;
            });
            // 這張卡的工作拿掉，別的視窗的還在
            var jobs = Directory.GetFiles(OutfitRenders.QueueDir, "*.job").Select(File.ReadAllText).ToList();
            Assert.Equal([$"{other}\t{otherDir}\n"], jobs);
        }
        finally
        {
            OutfitRenders.Cancel(otherDir);
        }
    }

    [Fact]
    public async Task 預覽畫完後不再重讀資料夾_要重畫時照常補上新的圖()
    {
        // 名字和其他測試的卡不同，預覽圖資料夾才不會共用
        var card = _tmp.Write("render.png", FakeCard.Chara("夏目", "葵",
            coordinate: FakeCard.Coordinate(Enumerable.Range(0, 7).Select(i => new[] { i + 1, 0, 0, 0, 0, 0, 0, 0, 0 }).ToArray()),
            status: FakeCard.Status(0)));
        var outDir = OutfitRenders.OutputDir(card);
        Directory.CreateDirectory(outDir);
        try
        {
            File.WriteAllBytes(Path.Combine(outDir, "0.png"), Png());
            File.WriteAllText(Path.Combine(outDir, "done.txt"), "7");
            await WithOutfitWindow(card, (_, _) => { }, async w =>
            {
                await WaitUntil(() => w.Outfits[0].Render != null);
                var first = w.Outfits[0].Render;
                Assert.Equal("畫不出來", w.Outfits[1].RenderPlaceholder);

                // 畫完後就不再讀資料夾，資料夾裡多了圖也不會變
                File.WriteAllBytes(Path.Combine(outDir, "1.png"), Png());
                w.UpdateRender();
                Assert.Null(w.Outfits[1].Render);

                // 重畫時 done.txt 會先被刪掉，之後要照常補上畫好的圖；沒改過的圖用原本讀的
                File.Delete(Path.Combine(outDir, "done.txt"));
                w.UpdateRender();
                Assert.NotNull(w.Outfits[1].Render);
                Assert.Same(first, w.Outfits[0].Render);
            });
        }
        finally
        {
            Directory.Delete(outDir, true);
        }
    }

    private static byte[] Png()
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Bitmap()));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task 關閉視窗時有還沒套用的順序先問可以取消()
    {
        var card = Card("a.png");
        await WithOutfitWindow(card, (p, o) => OutfitReorder.ApplyToFile(p, o), async w =>
        {
            w.Swap(w.Outfits[0], 3);
            w.Close();
            await AnswerDialog("取消");
            Assert.True(w.IsVisible, "按取消要留在視窗");
            Assert.True(w.IsReordered);

            w.Close();
            await AnswerDialog("是");
            await WaitUntil(() => !w.IsVisible);
        });
        Assert.Equal(4, FirstTop(card));
    }

    [Fact]
    public async Task 看大圖視窗打開時整張圖放進視窗()
    {
        var big = BitmapSource.Create(1600, 1600, 96, 96, PixelFormats.Bgra32, null, new byte[1600 * 1600 * 4], 1600 * 4);
        big.Freeze();
        (Size Shown, Size Area) layout = default;
        var r = await UiThread.OpenDialog(
            owner => new ImageViewerWindow("卡片", [("1. 套", big), ("2. 套", big)], 0).Floating(owner).Show(),
            dlg => dlg.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                layout = ((ImageViewerWindow)dlg).Layout;
                dlg.Close();
            }));
        AssertIndependent(r);
        Assert.True(layout.Area.Width > 0, "還沒排版");
        Assert.True(layout.Shown.Width <= layout.Area.Width + 0.5 && layout.Shown.Height <= layout.Area.Height + 0.5,
            $"圖 {layout.Shown} 比視窗 {layout.Area} 大");
        // 寬或高剛好貼齊視窗
        Assert.True(Math.Abs(layout.Shown.Width - layout.Area.Width) < 1 || Math.Abs(layout.Shown.Height - layout.Area.Height) < 1,
            $"圖 {layout.Shown} 沒有放大到符合視窗 {layout.Area}");
    }

    private static BitmapSource Bitmap()
    {
        var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 4 * 4);
        bmp.Freeze();
        return bmp;
    }

    private static void Press(Window w, Key key) =>
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        });
}
