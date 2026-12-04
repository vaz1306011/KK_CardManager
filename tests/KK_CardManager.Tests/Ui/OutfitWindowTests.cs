using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KK_CardManager.Tests.TestUtil;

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
