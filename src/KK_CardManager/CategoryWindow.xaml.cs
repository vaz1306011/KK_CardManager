using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using KK_CardManager.Core;

namespace KK_CardManager;

public partial class CategoryWindow : Window
{
    public sealed class Row
    {
        public string Name { get; set; } = "";
        public string Folder { get; set; } = "";
    }

    private readonly Settings _settings;
    private readonly SectionConfig _section;
    private readonly string? _root;
    private readonly ObservableCollection<Row> _rows;

    /// <summary>按了確定並已寫回設定（不是取消或直接關掉）。</summary>
    public bool Saved { get; private set; }

    public CategoryWindow(Settings settings, SectionConfig section, string? root)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _settings = settings;
        NestFindBox.IsChecked = settings.NestFindMenu;
        _section = section;
        _root = root;
        Title = $"類別設定 - {section.Name}";
        RootText.Text = root ?? "";
        InboxBox.Text = section.InboxFolder;
        FavoriteBox.Text = section.EffectiveFavoriteFolder;
        _rows = new ObservableCollection<Row>(section.Categories.Select(c => new Row
        {
            Name = c.Name,
            Folder = c.Folder.Length == 0 ? "." : c.Folder == c.Name ? "" : c.Folder,
        }));
        Grid.ItemsSource = _rows;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var row = new Row();
        _rows.Add(row);
        Grid.SelectedItem = row;
        Grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(row, Grid.Columns[0]);
        Grid.Focus();
        Grid.BeginEdit();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is Row r) _rows.Remove(r);
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);

    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (Grid.SelectedItem is not Row r) return;
        int i = _rows.IndexOf(r), j = i + delta;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        Grid.SelectedItem = r;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit();
        Grid.CommitEdit();
        try
        {
            var inbox = FileUtil.CheckItemPath(InboxBox.Text);
            var cats = new List<CategoryConfig>();
            foreach (var r in _rows.Where(r => r.Name.Trim().Length > 0 || r.Folder.Trim().Length > 0))
            {
                var name = r.Name.Trim();
                if (name.Length == 0) throw new InvalidOperationException("類別名稱不能是空的");
                if (name.IndexOfAny(['[', ']', ',', '/', '\\']) >= 0)
                    throw new InvalidOperationException($"類別名稱不能包含 [ ] , / \\：{name}");
                var f = r.Folder.Trim();
                var folder = f == "." ? "" : FileUtil.CheckItemPath(f.Length == 0 ? name : f);
                cats.Add(new CategoryConfig { Name = name, Folder = folder });
            }

            if (cats.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dupName)
                throw new InvalidOperationException($"類別名稱重複：{dupName.Key}");
            if (cats.GroupBy(c => c.Folder, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dupFolder)
                throw new InvalidOperationException($"資料夾重複：{(dupFolder.Key.Length == 0 ? "." : dupFolder.Key)}");
            if (cats.Any(c => c.Folder.Equals(inbox, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("類別資料夾不能和測試資料夾相同");

            var fav = FavoriteBox.Text.Trim();
            fav = fav.Length == 0 ? "" : FileUtil.CheckItemPath(fav);
            if (fav.Length > 0 && (fav.Equals(inbox, StringComparison.OrdinalIgnoreCase)
                                   || cats.Any(c => c.Folder.Equals(fav, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("最愛資料夾不能和類別資料夾或測試資料夾相同");

            // 測試資料夾改名時，把原本的資料夾一起改名
            if (_root != null && !inbox.Equals(_section.InboxFolder, StringComparison.OrdinalIgnoreCase))
            {
                var oldDir = Path.Combine(_root, _section.InboxFolder);
                var newDir = Path.Combine(_root, inbox);
                if (Directory.Exists(oldDir))
                {
                    if (Path.Exists(newDir))
                        throw new InvalidOperationException($"{newDir} 已經存在，無法把 {_section.InboxFolder} 改名過去");
                    Directory.CreateDirectory(Path.GetDirectoryName(newDir)!);
                    Directory.Move(oldDir, newDir);
                }
            }

            // 新類別直接在遊戲資料夾建立對應資料夾
            if (_root != null)
                foreach (var c in cats.Where(c => c.Folder.Length > 0))
                    Directory.CreateDirectory(Path.Combine(_root, c.Folder));

            _section.Categories = cats;
            _section.InboxFolder = inbox;
            _section.FavoriteFolder = fav;
            _settings.NestFindMenu = NestFindBox.IsChecked == true;
            Saved = true;
            Close();
        }
        catch (Exception ex)
        {
            Dialog.Show(this, ex.Message, Title, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
