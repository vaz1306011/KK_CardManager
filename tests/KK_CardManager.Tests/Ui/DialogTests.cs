using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Ui;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UiCollection
{
    public const string Name = "UI";
}

/// <summary>
/// 每種對話框都實際開出來再關掉：不能丟例外讓程式當掉、要在時間內關得掉（不會卡死），
/// 開著時主視窗還能操作，也不能一直蓋在主視窗上面（像獨立的視窗）。
/// </summary>
[Collection(UiCollection.Name)]
public sealed class DialogTests
{
    private static void AssertIndependent(DialogReport r)
    {
        Assert.Empty(r.Errors);
        Assert.NotNull(r.DialogType);
        Assert.True(r.OwnerEnabled, "對話框開著時主視窗被停用了，不能操作");
        Assert.True(r.NativeOwnerCleared, "對話框開啟後仍被主視窗擁有，會一直蓋在主視窗上面");
        Assert.True(r.ShowInTaskbar, "對話框沒有顯示在工作列，被蓋住時找不回來");
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var x in Find<T>(child)) yield return x;
        }
    }

    private static void Click(Window w, string label) =>
        Find<Button>(w).First(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public async Task 確認視窗按確定()
    {
        Task<MessageBoxResult>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ShowAsync(owner, "要刪除嗎？", "測試", MessageBoxButton.OKCancel, MessageBoxImage.Warning),
            dlg => Click(dlg, "確定"));
        AssertIndependent(r);
        Assert.Equal(MessageBoxResult.OK, await result!);
    }

    [Fact]
    public async Task 確認視窗按取消()
    {
        Task<MessageBoxResult>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ShowAsync(owner, "要刪除嗎？", "測試", MessageBoxButton.OKCancel),
            dlg => Click(dlg, "取消"));
        AssertIndependent(r);
        Assert.Equal(MessageBoxResult.Cancel, await result!);
    }

    [Fact]
    public async Task 確認視窗直接關閉當作取消()
    {
        Task<MessageBoxResult>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ShowAsync(owner, "要刪除嗎？", "測試", MessageBoxButton.YesNo));
        AssertIndependent(r);
        Assert.Equal(MessageBoxResult.No, await result!);
    }

    [Fact]
    public async Task 訊息視窗()
    {
        var r = await UiThread.OpenDialog(
            owner => Dialog.Show(owner, "完成", "測試", MessageBoxImage.Information),
            dlg => Click(dlg, "確定"));
        AssertIndependent(r);
    }

    [Fact]
    public async Task 選擇視窗()
    {
        Task<int>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ChooseAsync(owner, "選一個", "測試", ["甲", "乙", "丙"]),
            dlg => Click(dlg, "乙"));
        AssertIndependent(r);
        Assert.Equal(1, await result!);
    }

    [Fact]
    public async Task 選擇視窗取消()
    {
        Task<int>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ChooseAsync(owner, "選一個", "測試", ["甲", "乙"]),
            dlg => Click(dlg, "取消"));
        AssertIndependent(r);
        Assert.Equal(-1, await result!);
    }

    [Fact]
    public async Task 勾選視窗()
    {
        Task<bool[]?>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.ChecklistAsync(owner, "勾選", "測試", [("甲", true), ("乙", false)]),
            dlg =>
            {
                Find<CheckBox>(dlg).Last().IsChecked = true;
                Click(dlg, "確定");
            });
        AssertIndependent(r);
        var checks = await result!;
        Assert.Equal(new[] { true, true }, checks);
    }

    [Fact]
    public async Task 輸入視窗()
    {
        Task<string[]?>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.InputFieldsAsync(owner, "改名", "測試", [("姓", "舊"), ("名", "名字")]),
            dlg =>
            {
                Find<TextBox>(dlg).First().Text = "新";
                Click(dlg, "確定");
            });
        AssertIndependent(r);
        var fields = await result!;
        Assert.Equal(new[] { "新", "名字" }, fields);
    }

    [Fact]
    public async Task 輸入視窗取消()
    {
        Task<string?>? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.InputAsync(owner, "改名", "測試", "舊"),
            dlg => Click(dlg, "取消"));
        AssertIndependent(r);
        Assert.Null(await result!);
    }

    [Fact]
    public async Task 從對話框再開對話框()
    {
        // 例如編輯 tag 視窗裡問要新增到哪個分類
        Task<MessageBoxResult>? inner = null;
        bool innerOpened = false;
        var r = await UiThread.OpenDialog(
            owner => Dialog.Show(owner, "外層", "測試"),
            outer =>
            {
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                timer.Tick += (_, _) =>
                {
                    var w = Application.Current.Windows.OfType<Dialog>().FirstOrDefault(d => d != outer && d.IsLoaded);
                    if (w == null) return;
                    timer.Stop();
                    innerOpened = true;
                    Click(w, "確定");
                    outer.Close();
                };
                timer.Start();
                inner = Dialog.ShowAsync(outer, "內層", "測試");
            });
        AssertIndependent(r);
        Assert.True(innerOpened);
        Assert.Equal(MessageBoxResult.OK, await inner!);
    }

    [Fact]
    public async Task 編輯tag視窗套用()
    {
        using var tmp = new TempDir();
        var (lib, card) = TestLibrary.WithOneCard(tmp);
        TagSearchWindow? win = null;
        string? title = null;
        var r = await UiThread.OpenDialog(
            owner => (win = new TagSearchWindow(lib, [card]).Floating(owner)).Show(),
            dlg =>
            {
                title = dlg.Title;
                Click(dlg, "套用");
            });
        AssertIndependent(r);
        Assert.Equal("編輯 tag - 春野 櫻(KK_014000.png)", title);
        Assert.True(await UiThread.Dispatcher.InvokeAsync(() => win!.Applied));
    }

    [Fact]
    public async Task 編輯tag視窗取消()
    {
        using var tmp = new TempDir();
        var (lib, card) = TestLibrary.WithOneCard(tmp);
        TagSearchWindow? win = null;
        var r = await UiThread.OpenDialog(
            owner => (win = new TagSearchWindow(lib, [card]).Floating(owner)).Show(),
            dlg => Click(dlg, "取消"));
        AssertIndependent(r);
        Assert.False(await UiThread.Dispatcher.InvokeAsync(() => win!.Applied));
    }

    [Fact]
    public async Task 類別設定視窗取消()
    {
        var settings = new Settings();
        CategoryWindow? win = null;
        var r = await UiThread.OpenDialog(
            owner => (win = new CategoryWindow(settings, settings.Sections[0], null).Floating(owner)).Show(),
            dlg => Click(dlg, "取消"));
        AssertIndependent(r);
        Assert.False(await UiThread.Dispatcher.InvokeAsync(() => win!.Saved));
    }

    [Fact]
    public async Task 模組檢查視窗()
    {
        using var tmp = new TempDir();
        var (_, card) = TestLibrary.WithOneCard(tmp);
        string? title = null;
        var r = await UiThread.OpenDialog(
            owner => new ModCheckWindow([card], @"C:\不存在的遊戲資料夾", [], 0).Floating(owner).Show(),
            dlg =>
            {
                title = dlg.Title;
                dlg.Close();
            });
        AssertIndependent(r);
        Assert.Equal("模組檢查 - 春野 櫻(KK_014000.png)", title);
    }

    private static IEnumerable<(string File, int Line, string Text)> SourceLines(string pattern)
    {
        var src = Path.Combine(TestLibrary.RepoRoot, "src", "KK_CardManager");
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(src, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (Path.GetFileName(f), i + 1, line)));
    }

    /// <summary>
    /// 開視窗一律用 DialogWindow.Floating（不直接設定 Owner），也不用 ShowDialog：
    /// 直接設 Owner 會一直蓋在主視窗上面，ShowDialog 會停用主視窗（而且顯示後再改 Owner 會當掉）。
    /// 選資料夾等系統對話框（ShowDialog(this)）不算。
    /// </summary>
    [Fact]
    public void 開視窗都要用Floating而且不能用ShowDialog()
    {
        var offenders = SourceLines("*.cs")
            .Where(x => x.File != "DialogWindow.cs"
                        && (Regex.IsMatch(x.Text, @"\bOwner\s*=[^=]") || Regex.IsMatch(x.Text, @"\.ShowDialog\(\)")))
            .Select(x => $"{x.File}:{x.Line}: {x.Text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "請改用 .Floating(owner) 和 ShowAndWaitAsync()：\n" + string.Join("\n", offenders));
    }

    /// <summary>非模式的視窗按 IsCancel 的按鈕不會自己關掉，取消按鈕都要有 Click 關閉視窗。</summary>
    [Fact]
    public void 取消按鈕都會關閉視窗()
    {
        var offenders = SourceLines("*.xaml")
            .Where(x => x.Text.Contains("IsCancel=\"True\"") && !x.Text.Contains("Click="))
            .Select(x => $"{x.File}:{x.Line}: {x.Text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "取消按鈕沒有 Click：\n" + string.Join("\n", offenders));
    }
}
