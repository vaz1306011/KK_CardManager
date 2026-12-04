using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace KK_CardManager.Tests.Ui;

/// <summary>UI 測試共用：等條件成立、回答確認視窗、找按鈕和文字。</summary>
internal static class DialogHelpers
{
    internal static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition(), "等太久；開著的確認視窗：" + string.Join(" / ",
            Application.Current.Windows.OfType<Dialog>().Select(d => d.Title + "：" + string.Join(" ", Texts(d)))));
    }

    /// <summary>等確認視窗出現，按下 <paramref name="label"/>。</summary>
    internal static async Task AnswerDialog(string label)
    {
        Dialog? dlg = null;
        await WaitUntil(() => (dlg = Application.Current.Windows.OfType<Dialog>().FirstOrDefault(d => d.IsLoaded)) != null);
        FindButton(dlg!, label).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitUntil(() => !dlg!.IsVisible);
        // 讓等著確認結果的程式先跑完
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
    }

    internal static IEnumerable<string> Texts(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is TextBlock { Text: var t }) yield return t;
            if (child is TextBox { Text: var t2 }) yield return t2;
            foreach (var x in Texts(child)) yield return x;
        }
    }

    internal static Button FindButton(DependencyObject root, string label)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Button { Content: string c } b && c == label) return b;
            try
            {
                return FindButton(child, label);
            }
            catch (InvalidOperationException)
            {
            }
        }
        throw new InvalidOperationException($"找不到按鈕「{label}」");
    }
}
