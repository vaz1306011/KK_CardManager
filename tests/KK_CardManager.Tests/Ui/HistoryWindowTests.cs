using System.Windows;
using System.Windows.Controls.Primitives;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;
using static KK_CardManager.Tests.Ui.DialogHelpers;

namespace KK_CardManager.Tests.Ui;

/// <summary>歷史紀錄視窗：由新到舊列出動作、標出目前的狀態，點動作確認後回到它之前。</summary>
[Collection(UiCollection.Name)]
public sealed class HistoryWindowTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>三個加作者的動作，復原掉最後一個。</summary>
    private CardHistory History()
    {
        var history = new CardHistory(_tmp["history"]);
        var (lib, card) = TestLibrary.WithOneCard(_tmp);
        for (int i = 0; i < 3; i++)
        {
            var rec = history.Begin($"動作 {i}", lib.Section.Name, lib.Root).Track(lib).Cards([card]);
            lib.AddTag(card, lib.Cat("作者"), $"作者{i}");
            rec.Commit();
        }
        history.Step(history.Entries[2], undo: true);
        return history;
    }

    [Fact]
    public async Task 列出動作並標出目前的狀態_點動作回到它之前()
    {
        var history = History();
        var calls = new List<string>();
        string? rows = null;
        string? error = null;
        var r = await UiThread.OpenDialog(
            owner => new HistoryWindow(history,
                    () => { calls.Add("undo"); return Task.CompletedTask; },
                    () => { calls.Add("redo"); return Task.CompletedTask; },
                    id => { calls.Add(history.Entries.First(e => e.Id == id).Description); return Task.CompletedTask; })
                .Floating(owner).Show(),
            dlg => dlg.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var w = (HistoryWindow)dlg;
                    rows = string.Join("|", w.Rows.Select(x => x.Entry == null ? "目前" : x.Entry.Description + (x.Undone ? "(復原)" : "")));

                    // 點復原掉的動作：確認後回到它之前（等於重做到它前面）
                    var undone = w.Rows.First(x => x.Entry?.Description == "動作 0");
                    var choosing = w.Choose(undone);
                    await AnswerDialog("確定");
                    await choosing;

                    // 已經在它之前：只提示，不做事
                    var next = w.Rows.First(x => x.Entry?.Description == "動作 2");
                    var nothing = w.Choose(next);
                    await AnswerDialog("確定");
                    await nothing;

                    // 取消時不做事
                    var cancel = w.Choose(w.Rows.First(x => x.Entry?.Description == "動作 1"));
                    await AnswerDialog("取消");
                    await cancel;

                    // 復原 / 重做按鈕交給主視窗；兩個方向都還有動作可以做
                    FindButton(dlg, "復原（Ctrl+Z）").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    FindButton(dlg, "重做（Ctrl+Y）").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                catch (Exception ex)
                {
                    error = ex.ToString();
                }
                dlg.Close();
            }));
        Assert.Empty(r.Errors);
        if (error != null) throw new Xunit.Sdk.XunitException("UI 操作失敗：" + error);
        Assert.Equal("動作 2(復原)|目前|動作 1|動作 0", rows);
        Assert.Equal(["動作 0", "undo", "redo"], calls);
    }
}
