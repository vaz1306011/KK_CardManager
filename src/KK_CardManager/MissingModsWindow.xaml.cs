using System.Windows;
using System.Windows.Input;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>列出選取的卡片用到、但遊戲 mods 資料夾裡沒有的模組。</summary>
public partial class MissingModsWindow : Window
{
    private readonly IReadOnlyList<MissingMod> _missing;

    public MissingModsWindow(IReadOnlyList<MissingMod> missing, int cardCount, int installedCount)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _missing = missing;
        List.ItemsSource = missing;
        int affected = missing.SelectMany(m => m.Cards).Distinct().Count();
        SummaryText.Text = $"檢查了 {cardCount} 張卡（已安裝 {installedCount} 個模組）：" +
                           $"缺少 {missing.Count} 個模組，影響 {affected} 張卡。";
        List.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopySelected()));
    }

    private void CopySelected()
    {
        var guids = List.SelectedItems.Cast<MissingMod>().Select(m => m.Guid).ToList();
        if (guids.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, guids));
    }

    private void CopySelected_Click(object sender, RoutedEventArgs e) => CopySelected();

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_missing.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, _missing.Select(m => m.Guid)));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
