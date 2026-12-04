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
/// 列出角色卡每套服裝用到的衣服，附上遊戲選單裡的縮圖；視窗跟著主視窗選取的卡片切換。
/// 打開「遊戲預覽」時在背景開著 CharaStudio，切到還沒畫過的卡就請它畫出每套服裝實際的樣子；
/// 關掉開關或結束 KK_CardManager 時才關閉 CharaStudio；關掉這個視窗時繼續開著，下次打開直接沿用。
/// </summary>
public partial class OutfitWindow : Window
{
    private readonly string _gameRoot;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _cardPath;
    private string? _outDir;
    private IReadOnlyList<OutfitView> _outfits = [];
    private int _loadVersion;
    private DateTime _previewStarted;
    private bool _updatingToggle;

    public OutfitWindow(string gameRoot)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _gameRoot = gameRoot;
        _timer.Tick += (_, _) => UpdateRender();
        // 關掉這個視窗時背景的 CharaStudio 繼續開著，下次打開不用再等它載入；
        // 只有關掉「遊戲預覽」開關或結束 KK_CardManager 時才關閉
        Closed += (_, _) => _timer.Stop();
        Loaded += (_, _) =>
        {
            if (OutfitRenders.Status() != null) PreviewToggle.IsChecked = true;
        };
    }

    /// <summary>讀卡片的服裝並找出每件衣服的名稱和縮圖（在背景執行緒呼叫）。</summary>
    public static OutfitData Load(string cardPath, string gameRoot)
    {
        var outfits = CardOutfits.Read(cardPath);
        var outDir = OutfitRenders.OutputDir(cardPath);
        using var catalog = new ClothesCatalog(gameRoot);
        return new OutfitData(outfits.Select(o => new OutfitView(o.Index, $"{o.Index + 1}. {o.Name}", PartViews(o, catalog))).ToList(), outDir);
    }

    /// <summary>切換到另一張卡；快速連續切換時只顯示最後一張。</summary>
    public async Task ShowCard(string cardName, string cardPath)
    {
        if (cardPath == _cardPath) return;
        int version = ++_loadVersion;
        _cardPath = cardPath;
        Title = $"檢視服裝 - {cardName}";
        SummaryText.Text = "讀取服裝中…";
        OutfitData data;
        try
        {
            var gameRoot = _gameRoot;
            data = await Task.Run(() => Load(cardPath, gameRoot));
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            _outDir = null;
            _outfits = [];
            OutfitList.ItemsSource = null;
            SummaryText.Text = "讀取服裝失敗：" + ex.Message;
            return;
        }
        if (version != _loadVersion) return;

        _outDir = data.OutputDir;
        _outfits = data.Outfits;
        int missing = _outfits.Sum(o => o.Parts.Count(p => p.IsMissing));
        SummaryText.Text = $"共 {_outfits.Count} 套服裝" + (missing > 0 ? $"，有 {missing} 件衣服找不到（缺少模組或是這個遊戲沒有的衣服）。" : "。") +
                           "小圖是遊戲選單裡的圖示，顏色和花紋是衣服原本的樣子；打開「遊戲預覽」可以看到卡片實際的樣子。";
        OutfitList.ItemsSource = _outfits;

        // 以前畫過就直接顯示；開著預覽時沒畫過的交給背景遊戲
        if (OutfitRenders.IsDone(_outDir)) ShowRenders(OutfitRenders.LoadImages(_outDir), done: true);
        else if (PreviewToggle.IsChecked == true) Enqueue(force: false);
        UpdateRender();
    }

    #region 遊戲預覽

    private async void PreviewToggle_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle) return;
        try
        {
            if (!OutfitRenders.IsPluginInstalled(_gameRoot))
            {
                bool update = File.Exists(OutfitRenders.PluginPath(_gameRoot));
                if (!update && await Dialog.ShowAsync(this,
                        $"遊戲預覽要把 {OutfitRenders.PluginFileName} 安裝到遊戲的 BepInEx\\plugins 資料夾。\n" +
                        "這個外掛只有在 KK_CardManager 啟動 CharaStudio 時才會動作，平常開遊戲或 Studio 不受影響。\n\n要安裝嗎？",
                        Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    SetToggle(false);
                    return;
                }
                // 確認視窗開著時主視窗和這個視窗都能操作，可能已經把開關關掉或關了視窗
                if (PreviewToggle.IsChecked != true || !IsVisible) return;
                // 執行中的遊戲還是舊版外掛，先關掉再用新版重開
                if (update) OutfitRenders.Quit();
                OutfitRenders.InstallPlugin(_gameRoot);
            }
            if (OutfitRenders.Status() == null) OutfitRenders.StartStudio(_gameRoot);
            else OutfitRenders.KeepAlive();
        }
        catch (Exception ex)
        {
            SetToggle(false);
            Dialog.Show(this, "無法開啟遊戲預覽：" + ex.Message, Title, MessageBoxImage.Warning);
            return;
        }
        _previewStarted = DateTime.UtcNow;
        if (_outDir != null && !OutfitRenders.IsDone(_outDir)) Enqueue(force: false);
        _timer.Start();
        UpdateRender();
    }

    private void PreviewToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle) return;
        _timer.Stop();
        OutfitRenders.Quit();
        UpdateRender();
    }

    private void SetToggle(bool on)
    {
        _updatingToggle = true;
        PreviewToggle.IsChecked = on;
        _updatingToggle = false;
    }

    private void Rerender_Click(object sender, RoutedEventArgs e)
    {
        if (_outDir == null || PreviewToggle.IsChecked != true) return;
        Enqueue(force: true);
        UpdateRender();
    }

    /// <summary>請背景遊戲畫目前這張卡（取代還沒開始的其他工作）。</summary>
    private void Enqueue(bool force)
    {
        if (_cardPath == null || _outDir == null) return;
        if (!force && OutfitRenders.IsPending(_outDir)) return;
        try
        {
            OutfitRenders.Enqueue(_cardPath, _outDir);
        }
        catch (Exception ex)
        {
            RenderStatusText.Text = "無法產生預覽：" + ex.Message;
            return;
        }
        ShowRenders([], done: false);
    }

    /// <summary>更新狀態文字，把背景遊戲畫好的圖補上（開著預覽時每秒一次）。</summary>
    private void UpdateRender()
    {
        bool on = PreviewToggle.IsChecked == true;
        var status = on ? OutfitRenders.Status() : null;
        if (on && status == null && DateTime.UtcNow - _previewStarted > TimeSpan.FromSeconds(10))
        {
            // 遊戲被關掉或當掉了
            _timer.Stop();
            SetToggle(false);
            RenderStatusText.Text = "背景的 CharaStudio 已經關閉";
            RerenderButton.IsEnabled = false;
            return;
        }
        RerenderButton.IsEnabled = on && _outDir != null && status is "ready" or "busy";

        if (_outDir == null)
        {
            RenderStatusText.Text = on ? StatusText(status) : "";
            return;
        }
        bool done = OutfitRenders.IsDone(_outDir);
        var error = OutfitRenders.Error(_outDir);
        // KKS 卡在 KK 的 Studio 裡會補成 7 套（多的是空的），只看卡片本身有的服裝
        var images = OutfitRenders.LoadImages(_outDir).Where(kv => kv.Key < _outfits.Count).ToDictionary();
        if (done || error != null || images.Count > 0 || on) ShowRenders(images, done || error != null);
        else HideRenders();

        RenderStatusText.Text = error != null ? "產生預覽失敗：" + error
            : done ? (images.Count < _outfits.Count ? $"預覽完成，有 {_outfits.Count - images.Count} 套畫不出來" : "預覽是用遊戲產生的")
            : !on ? ""
            : status == "loading" ? StatusText(status)
            : $"產生預覽中… {images.Count} / {_outfits.Count}";
    }

    private string StatusText(string? status) => status == "loading"
        ? $"CharaStudio 在背景啟動中…（{(int)(DateTime.UtcNow - _previewStarted).TotalSeconds} 秒，要等模組載入完）"
        : "背景遊戲已就緒";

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

    private void HideRenders()
    {
        foreach (var o in _outfits) o.RenderVisibility = Visibility.Collapsed;
    }

    /// <summary>點預覽圖開大圖檢視，可以左右切換各套服裝。</summary>
    private void Render_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: OutfitView { Render: not null } view }) return;
        var images = _outfits.Where(o => o.Render != null).Select(o => (o.Title, o.Render!)).ToList();
        int index = images.FindIndex(i => i.Title == view.Title);
        var title = Title.StartsWith("檢視服裝 - ") ? Title["檢視服裝 - ".Length..] : Title;
        new ImageViewerWindow(title, images, Math.Max(index, 0)).Floating(this).Show();
        e.Handled = true;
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
