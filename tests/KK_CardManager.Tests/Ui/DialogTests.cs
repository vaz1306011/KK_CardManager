using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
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
/// 開出來後不能一直蓋在主視窗上面（Windows 的擁有者要解除）。
/// </summary>
[Collection(UiCollection.Name)]
public sealed class DialogTests
{
    private static void AssertOpenedFloating(DialogReport r)
    {
        Assert.Empty(r.Errors);
        Assert.NotNull(r.DialogType);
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
        MessageBoxResult result = default;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.Show(owner, "要刪除嗎？", "測試", MessageBoxButton.OKCancel, MessageBoxImage.Warning),
            dlg => Click(dlg, "確定"));
        AssertOpenedFloating(r);
        Assert.Equal(MessageBoxResult.OK, result);
    }

    [Fact]
    public async Task 確認視窗直接關閉當作取消()
    {
        MessageBoxResult result = default;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.Show(owner, "要刪除嗎？", "測試", MessageBoxButton.YesNo));
        AssertOpenedFloating(r);
        Assert.Equal(MessageBoxResult.No, result);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 對話框被其他程式蓋住時點主視窗：主視窗被 ShowDialog 停用了，要把對話框帶到前面，不然看起來像卡死。
    /// </summary>
    [Fact]
    public async Task 對話框開著時點主視窗會帶出對話框()
    {
        const int WM_SETCURSOR = 0x20, WM_LBUTTONDOWN = 0x201, HTERROR = -2;
        IntPtr handled = 0;
        var r = await UiThread.OpenDialog(
            owner => Dialog.Show(owner, "要刪除嗎？", "測試", MessageBoxButton.OKCancel),
            dlg =>
            {
                var ownerHwnd = new WindowInteropHelper(dlg.Owner).Handle;
                // 模擬在停用的主視窗上按下滑鼠
                handled = SendMessage(ownerHwnd, WM_SETCURSOR, ownerHwnd, (WM_LBUTTONDOWN << 16) | (HTERROR & 0xFFFF));
                dlg.Close();
            });
        AssertOpenedFloating(r);
        Assert.Equal(1, handled);
    }

    [Fact]
    public async Task 選擇視窗()
    {
        int result = -2;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.Choose(owner, "選一個", "測試", ["甲", "乙", "丙"]),
            dlg => Click(dlg, "乙"));
        AssertOpenedFloating(r);
        Assert.Equal(1, result);
    }

    [Fact]
    public async Task 勾選視窗()
    {
        bool[]? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.Checklist(owner, "勾選", "測試", [("甲", true), ("乙", false)]),
            dlg =>
            {
                Find<CheckBox>(dlg).Last().IsChecked = true;
                Click(dlg, "確定");
            });
        AssertOpenedFloating(r);
        Assert.Equal([true, true], result);
    }

    [Fact]
    public async Task 輸入視窗()
    {
        string[]? result = null;
        var r = await UiThread.OpenDialog(
            owner => result = Dialog.InputFields(owner, "改名", "測試", [("姓", "舊"), ("名", "名字")]),
            dlg =>
            {
                Find<TextBox>(dlg).First().Text = "新";
                Click(dlg, "確定");
            });
        AssertOpenedFloating(r);
        Assert.Equal(["新", "名字"], result);
    }

    [Fact]
    public async Task 從對話框再開對話框()
    {
        // 例如類別設定視窗裡跳出錯誤訊息
        MessageBoxResult inner = default;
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
                };
                timer.Start();
                inner = Dialog.Show(outer, "內層", "測試");
                outer.Close();
            });
        AssertOpenedFloating(r);
        Assert.True(innerOpened);
        Assert.Equal(MessageBoxResult.OK, inner);
    }

    [Fact]
    public async Task 編輯tag視窗()
    {
        using var tmp = new TempDir();
        var (lib, card) = TestLibrary.WithOneCard(tmp);
        bool? result = null;
        var r = await UiThread.OpenDialog(owner =>
            result = new TagSearchWindow(lib, [card]).Floating(owner).ShowDialog());
        AssertOpenedFloating(r);
        Assert.NotEqual(true, result);
    }

    [Fact]
    public async Task 類別設定視窗()
    {
        var settings = new Settings();
        bool? result = null;
        var r = await UiThread.OpenDialog(owner =>
            result = new CategoryWindow(settings, settings.Sections[0], null).Floating(owner).ShowDialog());
        AssertOpenedFloating(r);
        Assert.NotEqual(true, result);
    }

    [Fact]
    public async Task 模組檢查視窗()
    {
        // 不是 ShowDialog，主視窗開著時可以同時操作
        var r = await UiThread.OpenDialog(owner =>
            new ModCheckWindow([], @"C:\不存在的遊戲資料夾", [], 0).Floating(owner).Show());
        AssertOpenedFloating(r);
    }

    /// <summary>
    /// 程式碼裡不能直接設定 Owner 開視窗（會一直蓋在主視窗上面，ShowDialog 後再改 Owner 會當掉），
    /// 一律用 DialogWindow.Floating。
    /// </summary>
    [Fact]
    public void 開視窗都要用Floating()
    {
        var src = Path.Combine(TestLibrary.RepoRoot, "src", "KK_CardManager");
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && Path.GetFileName(f) != "DialogWindow.cs")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, i)))
            .Where(x => Regex.IsMatch(x.line, @"\bOwner\s*=[^=]"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "請改用 .Floating(owner)：\n" + string.Join("\n", offenders));
    }
}
