using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>讀好的服裝清單，以及這張卡的預覽圖資料夾。</summary>
public sealed record OutfitData(IReadOnlyList<OutfitView> Outfits, string OutputDir);

/// <summary>一件衣服的顯示資料。</summary>
public sealed record OutfitPartView(string SlotName, string Name, BitmapSource? Image, string? Placeholder, bool IsMissing, string ToolTip);

/// <summary>一套服裝的顯示資料；遊戲畫的預覽圖會在產生後補上。</summary>
public sealed class OutfitView(int index, string title, IReadOnlyList<OutfitPartView> parts) : INotifyPropertyChanged
{
    public int Index { get; } = index;
    public string Title { get; } = title;
    public IReadOnlyList<OutfitPartView> Parts { get; } = parts;

    private BitmapSource? _render;

    public BitmapSource? Render
    {
        get => _render;
        set
        {
            _render = value;
            OnPropertyChanged(nameof(Render));
        }
    }

    private string? _renderPlaceholder;

    public string? RenderPlaceholder
    {
        get => _renderPlaceholder;
        set
        {
            _renderPlaceholder = value;
            OnPropertyChanged(nameof(RenderPlaceholder));
        }
    }

    private Visibility _renderVisibility = Visibility.Collapsed;

    /// <summary>還沒產生過預覽時不佔位置。</summary>
    public Visibility RenderVisibility
    {
        get => _renderVisibility;
        set
        {
            _renderVisibility = value;
            OnPropertyChanged(nameof(RenderVisibility));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 列出角色卡每套服裝用到的衣服，附上遊戲選單裡的縮圖；
/// 也可以用遊戲本身（CharaStudio）畫出每套服裝實際的樣子。
/// </summary>
public partial class OutfitWindow : Window
{
    private readonly string _cardPath;
    private readonly string _gameRoot;
    private readonly string _outDir;
    private readonly IReadOnlyList<OutfitView> _outfits;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _renderStarted;

    public OutfitWindow(string cardName, string cardPath, string gameRoot, OutfitData data)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        Title = $"檢視服裝 - {cardName}";
        _cardPath = cardPath;
        _gameRoot = gameRoot;
        _outDir = data.OutputDir;
        _outfits = data.Outfits;
        int missing = _outfits.Sum(o => o.Parts.Count(p => p.IsMissing));
        SummaryText.Text = $"共 {_outfits.Count} 套服裝" + (missing > 0 ? $"，有 {missing} 件衣服找不到（缺少模組或是這個遊戲沒有的衣服）。" : "。") +
                           "小圖是遊戲選單裡的圖示，顏色和花紋是衣服原本的樣子；按「用遊戲產生預覽」可以看到卡片實際的樣子。";
        OutfitList.ItemsSource = _outfits;
        _timer.Tick += (_, _) => UpdateRender();
        Closed += (_, _) => _timer.Stop();

        // 以前產生過就直接顯示
        if (Directory.Exists(_outDir))
        {
            ShowRenders(OutfitRenders.LoadImages(_outDir), done: OutfitRenders.IsDone(_outDir));
            if (OutfitRenders.IsDone(_outDir))
            {
                RenderButton.Content = "重新產生預覽";
                RenderStatusText.Text = "預覽是之前用遊戲產生的";
            }
            else if (OutfitRenders.Status() != null)
            {
                // 上次還沒畫完，遊戲還開著的話繼續等
                _renderStarted = DateTime.UtcNow;
                RenderButton.IsEnabled = false;
                _timer.Start();
            }
        }
    }

    /// <summary>讀卡片的服裝並找出每件衣服的名稱和縮圖（在背景執行緒呼叫）。</summary>
    public static OutfitData Load(string cardPath, string gameRoot)
    {
        var outfits = CardOutfits.Read(cardPath);
        var outDir = OutfitRenders.OutputDir(cardPath);
        using var catalog = new ClothesCatalog(gameRoot);
        return new OutfitData(outfits.Select(o => new OutfitView(o.Index, $"{o.Index + 1}. {o.Name}", PartViews(o, catalog))).ToList(), outDir);
    }

    #region 遊戲產生的預覽

    private void Render_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!OutfitRenders.IsPluginInstalled(_gameRoot))
            {
                bool update = File.Exists(OutfitRenders.PluginPath(_gameRoot));
                if (!update && Dialog.Show(this,
                        $"產生預覽要把 {OutfitRenders.PluginFileName} 安裝到遊戲的 BepInEx\\plugins 資料夾。\n" +
                        "這個外掛只有在 KK_CardManager 啟動 CharaStudio 時才會動作，平常開遊戲或 Studio 不受影響。\n\n要安裝嗎？",
                        Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
                OutfitRenders.InstallPlugin(_gameRoot);
                if (update && OutfitRenders.Status() != null)
                {
                    // 正在執行的遊戲還是舊版外掛，要重開才會換新
                    OutfitRenders.Quit();
                    Dialog.Show(this, "已更新預覽外掛，正在關閉執行中的 CharaStudio，等它關閉後再按一次。", Title);
                    return;
                }
            }

            if (OutfitRenders.Status() == null) OutfitRenders.StartStudio(_gameRoot);
            OutfitRenders.Enqueue(_cardPath, _outDir);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "無法產生預覽：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        foreach (var o in _outfits)
        {
            o.Render = null;
            o.RenderPlaceholder = "等待中…";
            o.RenderVisibility = Visibility.Visible;
        }
        RenderButton.IsEnabled = false;
        _renderStarted = DateTime.UtcNow;
        UpdateRender();
        _timer.Start();
    }

    /// <summary>每秒看一下外掛的進度，把畫好的圖補上。</summary>
    private void UpdateRender()
    {
        var images = OutfitRenders.LoadImages(_outDir);
        bool done = OutfitRenders.IsDone(_outDir);
        var error = OutfitRenders.Error(_outDir);
        var status = OutfitRenders.Status();
        ShowRenders(images, done || error != null);

        if (done || error != null)
        {
            _timer.Stop();
            RenderButton.IsEnabled = true;
            RenderButton.Content = "重新產生預覽";
            RenderStatusText.Text = error != null ? "產生預覽失敗：" + error
                : images.Count < _outfits.Count ? $"預覽完成，有 {_outfits.Count - images.Count} 套畫不出來" : "預覽完成";
            return;
        }
        if (status == null && DateTime.UtcNow - _renderStarted > TimeSpan.FromSeconds(10))
        {
            _timer.Stop();
            RenderButton.IsEnabled = true;
            RenderStatusText.Text = "CharaStudio 已經關閉，預覽沒有完成";
            return;
        }
        var elapsed = (int)(DateTime.UtcNow - _renderStarted).TotalSeconds;
        RenderStatusText.Text = status == "loading"
            ? $"CharaStudio 啟動中…（{elapsed} 秒，第一次啟動要等模組載入完）"
            : $"產生預覽中… {images.Count} / {_outfits.Count}";
    }

    private void ShowRenders(Dictionary<int, BitmapSource> images, bool done)
    {
        foreach (var o in _outfits)
        {
            o.RenderVisibility = Visibility.Visible;
            if (images.TryGetValue(o.Index, out var img))
            {
                o.Render = img;
                o.RenderPlaceholder = null;
            }
            else
            {
                o.Render = null;
                o.RenderPlaceholder = done ? "畫不出來" : "等待中…";
            }
        }
    }

    private void Render_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: OutfitView view }) return;
        var file = Path.Combine(_outDir, view.Index + ".png");
        if (!File.Exists(file)) return;
        try
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "無法開啟圖片：" + ex.Message, Title);
        }
    }

    #endregion

    private static List<OutfitPartView> PartViews(Outfit outfit, ClothesCatalog catalog)
    {
        var result = new List<OutfitPartView>();
        foreach (var part in outfit.Parts)
        {
            var item = catalog.Find(part);
            if (part is { Id: 0, ModGuid: null } || IsNone(item)) continue; // 沒穿
            result.Add(PartView(part, item, catalog));

            // 上衣是水手服或制服外套時，接著列出三個零件
            if (part.Category == 105 && item?.Kind is 1 or 2)
            {
                foreach (var sub in item.Kind == 1 ? outfit.SailorParts : outfit.JacketParts)
                {
                    var subItem = catalog.Find(sub);
                    if (!IsNone(subItem)) result.Add(PartView(sub, subItem, catalog));
                }
            }
        }
        return result;
    }

    /// <summary>遊戲清單裡代表「沒有」的項目（名稱是「なし」，有些模組也用這個名稱）。</summary>
    private static bool IsNone(ClothesItem? item) => item is { Name: "なし" };

    private static OutfitPartView PartView(OutfitPart part, ClothesItem? item, ClothesCatalog catalog)
    {
        var source = part.ModGuid != null ? $"模組：{part.ModGuid}" : "遊戲原本的衣服";
        if (item == null)
        {
            var reason = part.ModGuid != null && !catalog.IsInstalled(part.ModGuid) ? "缺少模組" : "找不到";
            return new OutfitPartView(part.SlotName, reason, null, reason, true,
                $"{part.SlotName}：{reason}\n{source}\n編號：{part.Id}");
        }
        var image = catalog.Thumbnail(item);
        var name = string.IsNullOrWhiteSpace(item.Name) ? $"（編號 {part.Id}）" : item.Name;
        return new OutfitPartView(part.SlotName, name, image, image == null ? "沒有縮圖" : null, false,
            $"{part.SlotName}：{name}\n{source}\n編號：{part.Id}");
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
