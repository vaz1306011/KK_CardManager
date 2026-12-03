using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>列出選取的卡片用到的模組：缺少的排在前面，其餘是已安裝的依賴模組。</summary>
public partial class ModCheckWindow : Window
{
    private readonly IReadOnlyList<UsedMod> _mods;

    public ModCheckWindow(IReadOnlyList<UsedMod> mods, int cardCount, int installedCount)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _mods = mods;
        var missing = mods.Where(m => m.IsMissing).ToList();
        int affected = missing.SelectMany(m => m.Cards).Distinct().Count();
        SummaryText.Text = $"檢查了 {cardCount} 張卡，用到 {mods.Count} 個模組（遊戲裡共安裝 {installedCount} 個）：" +
                           (missing.Count == 0
                               ? "沒有缺少模組。"
                               : $"缺少 {missing.Count} 個，影響 {affected} 張卡；已安裝 {mods.Count - missing.Count} 個。");
        // 有缺的時候預設只看缺少的
        MissingOnlyBox.IsChecked = missing.Count > 0;
        MissingOnlyBox.IsEnabled = missing.Count > 0;
        UpdateList();
        List.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopySelected()));
    }

    private void UpdateList() =>
        List.ItemsSource = MissingOnlyBox.IsChecked == true ? _mods.Where(m => m.IsMissing).ToList() : _mods;

    private void MissingOnlyBox_Changed(object sender, RoutedEventArgs e) => UpdateList();

    private void CopySelected()
    {
        var guids = List.SelectedItems.Cast<UsedMod>().Select(m => m.Guid).ToList();
        if (guids.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, guids));
    }

    private void CopySelected_Click(object sender, RoutedEventArgs e) => CopySelected();

    private void CopyMissing_Click(object sender, RoutedEventArgs e)
    {
        var guids = _mods.Where(m => m.IsMissing).Select(m => m.Guid).ToList();
        if (guids.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, guids));
    }

    /// <summary>一次最多開幾個搜尋頁，避免一口氣開一堆分頁。</summary>
    private const int MaxSearchTabs = 10;

    private List<UsedMod> SelectedMissing => List.SelectedItems.Cast<UsedMod>().Where(m => m.IsMissing).ToList();

    private void ListMenu_Opened(object sender, RoutedEventArgs e)
    {
        int n = SelectedMissing.Count;
        SearchMenu.Header = n > 1 ? $"用 Google 搜尋（{Math.Min(n, MaxSearchTabs)} 個）" : "用 Google 搜尋";
        // 缺少的模組只能搜尋，已安裝的模組只能開啟檔案位置
        SearchMenu.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenLocationMenu.Visibility = List.SelectedItem is UsedMod { IsMissing: false } ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>在檔案總管裡選取已安裝模組的檔案。</summary>
    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not UsedMod { Installed: { } mod }) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{mod.Path}\"") { UseShellExecute = true });
    }

    private void Search_Click(object sender, RoutedEventArgs e) => Search(SelectedMissing);

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListViewItem { Content: UsedMod { IsMissing: true } mod })
            Search([mod]);
    }

    /// <summary>用 Google 搜尋模組 GUID（加上 koikatsu 縮小範圍）。</summary>
    private void Search(IEnumerable<UsedMod> mods)
    {
        foreach (var m in mods.Take(MaxSearchTabs))
        {
            var url = "https://www.google.com/search?q=" + Uri.EscapeDataString($"\"{m.Guid}\" koikatsu");
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Dialog.Show(this, "無法開啟網站：" + ex.Message, Title);
                return;
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
