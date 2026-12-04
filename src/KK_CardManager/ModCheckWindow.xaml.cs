using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>列出選取的卡片用到的模組：缺少的排在前面，其餘是已安裝的依賴模組。</summary>
public partial class ModCheckWindow : Window
{
    private readonly List<Card> _cards;
    private readonly string _gameRoot;
    private IReadOnlyList<UsedMod> _mods = [];

    /// <summary>重新整理後通知主視窗：已安裝的模組可能變了，清單的「模組」欄也要重新檢查。</summary>
    public event Action? Refreshed;

    public ModCheckWindow(List<Card> cards, string gameRoot, IReadOnlyList<UsedMod> mods, int installedCount)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        Title = Card.WindowTitle("模組檢查", cards);
        _cards = cards;
        _gameRoot = gameRoot;
        List.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopySelected()));
        SetResult(mods, installedCount, firstTime: true);
    }

    /// <summary>掃描 mods 資料夾，比對卡片用到的模組（在背景執行緒呼叫）。</summary>
    public static (List<UsedMod> Used, int InstalledCount) Check(List<Card> cards, string gameRoot, IProgress<string>? progress = null)
    {
        var installed = ModIndex.Scan(gameRoot, progress);
        progress?.Report("讀取卡片中…");
        var usages = cards.Select(c => (c, CardMods.Read(c.Paths[0]))).ToList();
        return (ModChecker.Check(usages, installed), installed.Count);
    }

    private void SetResult(IReadOnlyList<UsedMod> mods, int installedCount, bool firstTime)
    {
        _mods = mods;
        var missing = mods.Where(m => m.IsMissing).ToList();
        int affected = missing.SelectMany(m => m.Cards).Distinct().Count();
        SummaryText.Text = $"檢查了 {_cards.Count} 張卡，用到 {mods.Count} 個模組（遊戲裡共安裝 {installedCount} 個）：" +
                           (mods.Count == 0 ? "沒有用到模組。"
                               : missing.Count == 0
                                   ? "沒有缺少模組。"
                                   : $"缺少 {missing.Count} 個，影響 {affected} 張卡；已安裝 {mods.Count - missing.Count} 個。");
        // 有缺的時候預設只看缺少的；重新整理時保留使用者的選擇，缺少的都補齊了才改成看全部
        if (firstTime || missing.Count == 0) MissingOnlyBox.IsChecked = missing.Count > 0;
        MissingOnlyBox.IsEnabled = missing.Count > 0;
        UpdateList();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (!RefreshButton.IsEnabled) return;
        RefreshButton.IsEnabled = false;
        var summary = SummaryText.Text;
        var progress = new Progress<string>(s => SummaryText.Text = s);
        SummaryText.Text = "掃描模組中…";
        var (cards, gameRoot) = (_cards.Where(c => c.Paths.Count > 0).ToList(), _gameRoot);
        try
        {
            var (used, installedCount) = await Task.Run(() => Check(cards, gameRoot, progress));
            SetResult(used, installedCount, firstTime: false);
            Refreshed?.Invoke();
        }
        catch (Exception ex)
        {
            SummaryText.Text = summary;
            Dialog.Show(this, "檢查模組失敗：" + ex.Message, Title, MessageBoxImage.Warning);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F5) return;
        e.Handled = true;
        _ = RefreshAsync();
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

    /// <summary>用 Google 搜尋模組 GUID。</summary>
    private void Search(IEnumerable<UsedMod> mods)
    {
        foreach (var m in mods.Take(MaxSearchTabs))
        {
            var url = "https://www.google.com/search?q=" + Uri.EscapeDataString(m.Guid);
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
