using System.Windows;

namespace KK_CardManager;

internal static class WindowExtensions
{
    /// <summary>
    /// 先用 <paramref name="owner"/> 決定初始位置（置中在它上面），顯示出來後解除擁有關係並顯示在工作列，
    /// 讓視窗不會一直蓋在原本的視窗上面，可以切換到後面。
    /// </summary>
    public static T Floating<T>(this T win, Window owner) where T : Window
    {
        win.Owner = owner;
        win.ShowInTaskbar = true;
        win.ContentRendered += (_, _) => win.Owner = null;
        return win;
    }
}
