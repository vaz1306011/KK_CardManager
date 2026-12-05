using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static KK_CardManager.Tests.Ui.DialogHelpers;

namespace KK_CardManager.Tests.Ui;

[Collection(UiCollection.Name)]
public sealed class SmoothScrollerTests
{
    [Fact]
    public async Task 清單滾一格平滑捲動固定像素()
    {
        var offsets = new List<double>();
        var r = await UiThread.OpenDialog(
            owner =>
            {
                var list = new ListBox();
                for (int i = 0; i < 100; i++) list.Items.Add($"項目 {i}");
                SmoothScroller.SetWheel(list, true);
                new Window { Owner = owner, Width = 300, Height = 300, Content = list }.Show();
            },
            dlg => dlg.Dispatcher.BeginInvoke(async () =>
            {
                var list = (ListBox)dlg.Content;
                var sv = list.FindDescendant<ScrollViewer>()!;
                sv.ScrollChanged += (_, _) => offsets.Add(sv.VerticalOffset);
                list.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -Mouse.MouseWheelDeltaForOneLine)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                });
                await WaitUntil(() => sv.VerticalOffset == 100);
                dlg.Close();
            }));
        Assert.Empty(r.Errors);
        // 中間經過好幾個位置，不是一次跳到定點
        Assert.True(offsets.Count > 1, "沒有分成好幾步捲動：" + string.Join(", ", offsets));
        Assert.Equal(100, offsets[^1]);
    }
}
