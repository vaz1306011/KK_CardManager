using System.IO;
using System.Windows;
using KK_CardManager.Core;

namespace KK_CardManager;

public partial class CategoryWindow : Window
{
    private readonly Settings _settings;
    private readonly SectionConfig _section;
    private readonly string? _root;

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
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var inbox = FileUtil.CheckItemPath(InboxBox.Text);
            var cats = _section.Categories;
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
