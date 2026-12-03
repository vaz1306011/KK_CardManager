using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using KK_CardManager.Core;
using Microsoft.Win32;

namespace KK_CardManager;

public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly ObservableCollection<CardItem> _cards = [];

    public MainWindow()
    {
        InitializeComponent();
        CardList.ItemsSource = _cards;
        _cards.CollectionChanged += (_, _) => UpdateDropHint();

        AuthorRootBox.Text = _settings.AuthorRoot;
        WorkRootBox.Text = _settings.WorkRoot;
        DeleteSourceBox.IsChecked = _settings.DeleteSource;
        RefreshFolderLists();
    }

    private void UpdateDropHint() =>
        DropHint.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void RefreshFolderLists()
    {
        var author = AuthorBox.Text;
        var work = WorkBox.Text;
        AuthorBox.ItemsSource = CardOrganizer.ListFolders(_settings.AuthorRoot).ToList();
        WorkBox.ItemsSource = CardOrganizer.ListFolders(_settings.WorkRoot).ToList();
        AuthorBox.Text = author;
        WorkBox.Text = work;
    }

    #region 設定

    private void ApplyRootBoxes()
    {
        _settings.AuthorRoot = AuthorRootBox.Text.Trim();
        _settings.WorkRoot = WorkRootBox.Text.Trim();
        RefreshFolderLists();
    }

    private void RootBox_LostFocus(object sender, RoutedEventArgs e) => ApplyRootBoxes();

    private void BrowseAuthorRoot_Click(object sender, RoutedEventArgs e) => BrowseInto(AuthorRootBox);

    private void BrowseWorkRoot_Click(object sender, RoutedEventArgs e) => BrowseInto(WorkRootBox);

    private void BrowseInto(System.Windows.Controls.TextBox box)
    {
        var dlg = new OpenFolderDialog();
        if (Directory.Exists(box.Text)) dlg.InitialDirectory = box.Text;
        if (dlg.ShowDialog(this) != true) return;
        box.Text = dlg.FolderName;
        ApplyRootBoxes();
    }

    private void DeleteSource_Changed(object sender, RoutedEventArgs e) =>
        _settings.DeleteSource = DeleteSourceBox.IsChecked == true;

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        ApplyRootBoxes();
        try { _settings.Save(); }
        catch (Exception) { }
    }

    #endregion

    #region 拖入卡片

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        var files = paths.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*.png", SearchOption.AllDirectories)
                : [p])
            .Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .Where(p => !_cards.Any(c => string.Equals(c.SourcePath, p, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var items = files.Select(f => new CardItem(f)).ToList();
        foreach (var item in items) _cards.Add(item);
        await Task.WhenAll(items.Select(i => i.LoadAsync()));
    }

    #endregion

    #region 整理

    private void Organize_Click(object sender, RoutedEventArgs e)
    {
        ApplyRootBoxes();
        var targets = (CardList.SelectedItems.Count > 0
                ? CardList.SelectedItems.Cast<CardItem>()
                : _cards)
            .Where(c => !c.Done)
            .ToList();
        if (targets.Count == 0) return;

        var organizer = new CardOrganizer(_settings);
        var author = AuthorBox.Text;
        var work = WorkBox.Text;
        foreach (var card in targets)
        {
            try
            {
                var r = organizer.Organize(card.SourcePath, author, work);
                card.Status = (r.AlreadyExisted ? "已存在：" : "→ ") + r.AuthorPath
                    + (r.WorkPath != null ? $"\n→ {r.WorkPath}（硬連結）" : "");
                card.Done = true;
            }
            catch (Exception ex)
            {
                card.Status = "失敗：" + ex.Message;
            }
        }
        RefreshFolderLists();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in CardList.SelectedItems.Cast<CardItem>().ToList()) _cards.Remove(c);
    }

    private void ClearDone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _cards.Where(c => c.Done).ToList()) _cards.Remove(c);
    }

    #endregion
}
