using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
public sealed class OutfitView(int index, string name, bool fixedName, IReadOnlyList<OutfitPartView> parts) : INotifyPropertyChanged
{
    /// <summary>卡片裡原本的服裝編號（調整順序後也不變）。</summary>
    public int Index { get; } = index;

    /// <summary>原本位置的名稱，或 MoreOutfits 的服裝自己的名稱。</summary>
    public string Name { get; } = name;

    /// <summary>名稱屬於位置（校服、泳裝…）而不是服裝本身。</summary>
    public bool FixedName { get; } = fixedName;

    public IReadOnlyList<OutfitPartView> Parts { get; } = parts;

    private string _title = "";

    /// <summary>目前位置和位置的名稱。</summary>
    public string Title
    {
        get => _title;
        set
        {
            _title = value;
            OnPropertyChanged(nameof(Title));
        }
    }

    private string? _movedFrom;

    /// <summary>調整順序後從哪個位置搬來的；沒動時是 null。</summary>
    public string? MovedFrom
    {
        get => _movedFrom;
        set
        {
            _movedFrom = value;
            OnPropertyChanged(nameof(MovedFrom));
            OnPropertyChanged(nameof(MovedVisibility));
        }
    }

    public Visibility MovedVisibility => _movedFrom == null ? Visibility.Collapsed : Visibility.Visible;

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
/// 列出一張角色卡每套服裝用到的衣服，附上遊戲選單裡的縮圖；每張卡一個視窗，可以同時開好幾個。
/// 打開「遊戲預覽」時在背景開著 CharaStudio，請它畫出每套服裝實際的樣子；開著好幾個視窗時都會畫，
/// 最後點的視窗先畫。預覽開關所有視窗共用，關掉開關或結束 KK_CardManager 時才關閉 CharaStudio；
/// 關掉視窗時繼續開著，下次打開直接沿用。
/// 服裝放錯位置時可以調整順序（例如校服和泳裝對調），整套服裝連同飾品一起搬，按「套用順序」才寫入卡片。
/// </summary>
public partial class OutfitWindow : Window
{
    private readonly string _gameRoot;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _cardName;
    private string? _cardPath;
    private string? _outDir;
    private ObservableCollection<OutfitView> _outfits = [];
    private int _loadVersion;
    private DateTime _previewStarted;
    private bool _updatingToggle;

    public OutfitWindow(string gameRoot)
    {
        InitializeComponent();
        DialogWindow.HideMinMaxButtons(this);
        _gameRoot = gameRoot;
        _timer.Tick += (_, _) => UpdateRender();
        Closing += async (_, e) =>
        {
            if (!HasPendingOrder) return;
            e.Cancel = true;
            if (await ConfirmCloseAsync()) Close();
        };
        // 關掉這個視窗時背景的 CharaStudio 繼續開著，下次打開不用再等它載入；
        // 只有關掉「遊戲預覽」開關或結束 KK_CardManager 時才關閉。這張卡沒畫完的話不用再畫了
        Closed += (_, _) =>
        {
            _timer.Stop();
            PreviewSwitched -= OnPreviewSwitched;
            if (_outDir != null && !OutfitRenders.IsDone(_outDir)) OutfitRenders.Cancel(_outDir);
        };
        PreviewSwitched += OnPreviewSwitched;
        // 點到這個視窗時先畫這張卡
        Activated += (_, _) =>
        {
            if (PreviewToggle.IsChecked == true && _outDir != null && !OutfitRenders.IsDone(_outDir)) Enqueue(force: false);
        };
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
        return new OutfitData(outfits.Select(o => new OutfitView(o.Index, o.Name, o.FixedName, PartViews(o, catalog))).ToList(), outDir);
    }

    /// <summary>把新的服裝順序寫入卡片（卡片路徑、order[新位置] = 原本的服裝編號），由主視窗處理卡片清單的更新；失敗時丟出例外。</summary>
    public Action<string, IReadOnlyList<int>>? ApplyOrder { get; set; }

    /// <summary>這個視窗顯示的卡片。</summary>
    public string? CardPath => _cardPath;

    /// <summary>顯示一張卡（開視窗時，以及寫入服裝順序後重新讀取）。</summary>
    public async Task ShowCard(string cardName, string cardPath)
    {
        if (cardPath == _cardPath) return;
        int version = ++_loadVersion;
        _cardName = cardName;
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
            UpdateOrder();
            SummaryText.Text = "讀取服裝失敗：" + ex.Message;
            return;
        }
        if (version != _loadVersion) return;

        _outDir = data.OutputDir;
        _outfits = new ObservableCollection<OutfitView>(data.Outfits);
        int missing = _outfits.Sum(o => o.Parts.Count(p => p.IsMissing));
        SummaryText.Text = $"共 {_outfits.Count} 套服裝" + (missing > 0 ? $"，有 {missing} 件衣服找不到（缺少模組或是這個遊戲沒有的衣服）。" : "。") +
                           "小圖是遊戲選單裡的圖示，顏色和花紋是衣服原本的樣子；打開「遊戲預覽」可以看到卡片實際的樣子。" +
                           "服裝放錯位置時，用每套右邊的按鈕調整順序，再按「套用順序」寫入卡片。";
        OutfitList.ItemsSource = _outfits;
        UpdateOrder();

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
        // 其他視窗的卡也排進去，這個視窗的最後排，最先畫
        PreviewSwitched?.Invoke(this, true);
        PreviewStarted(DateTime.UtcNow);
    }

    private void PreviewToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle) return;
        OutfitRenders.Quit();
        PreviewSwitched?.Invoke(this, false);
        PreviewStopped();
    }

    /// <summary>某個服裝視窗打開或關掉了「遊戲預覽」（所有視窗共用同一個背景遊戲）。</summary>
    private static event Action<OutfitWindow, bool>? PreviewSwitched;

    private void OnPreviewSwitched(OutfitWindow source, bool on)
    {
        if (source == this || (PreviewToggle.IsChecked == true) == on) return;
        SetToggle(on);
        if (on) PreviewStarted(DateTime.UtcNow);
        else PreviewStopped();
    }

    private void PreviewStarted(DateTime started)
    {
        _previewStarted = started;
        if (_outDir != null && !OutfitRenders.IsDone(_outDir)) Enqueue(force: false);
        _timer.Start();
        UpdateRender();
    }

    private void PreviewStopped()
    {
        _timer.Stop();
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

    /// <summary>請背景遊戲畫目前這張卡（取代其他工作，已經畫好的服裝留著）；<paramref name="force"/> 為 true 時全部重畫。</summary>
    private void Enqueue(bool force)
    {
        if (_cardPath == null || _outDir == null) return;
        try
        {
            OutfitRenders.Enqueue(_cardPath, _outDir, force);
        }
        catch (Exception ex)
        {
            RenderStatusText.Text = "無法產生預覽：" + ex.Message;
            return;
        }
        if (force) ShowRenders([], done: false);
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
            : status == "busy" && !string.Equals(OutfitRenders.Current(), _outDir, StringComparison.OrdinalIgnoreCase)
                ? $"等待中：背景遊戲正在畫其他視窗的卡（這張已畫 {images.Count} / {_outfits.Count}）"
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

    #region 調整順序

    /// <summary>目前顯示的順序。</summary>
    internal IReadOnlyList<OutfitView> Outfits => _outfits;

    /// <summary>順序有沒有改過。</summary>
    internal bool IsReordered => _outfits.Select((o, i) => o.Index != i).Any(x => x);

    /// <summary>位置的名稱：KK 的校服、泳裝等是位置的名稱；MoreOutfits 多出來的服裝名稱跟著服裝走。</summary>
    private string SlotName(int position, OutfitView content)
    {
        var original = _outfits.FirstOrDefault(o => o.Index == position);
        return original is { FixedName: true } ? original.Name : content.Name;
    }

    /// <summary>更新每套的標題、搬動說明和按鈕。</summary>
    private void UpdateOrder()
    {
        for (int i = 0; i < _outfits.Count; i++)
        {
            var o = _outfits[i];
            o.Title = $"{i + 1}. {SlotName(i, o)}";
            o.MovedFrom = o.Index == i ? null : $"原本在第 {o.Index + 1} 套「{o.Name}」";
        }
        bool changed = IsReordered;
        ApplyOrderButton.IsEnabled = changed;
        ResetOrderButton.IsEnabled = changed;
    }

    private void Move(OutfitView view, int to)
    {
        int from = _outfits.IndexOf(view);
        if (from < 0 || to < 0 || to >= _outfits.Count || from == to) return;
        _outfits.Move(from, to);
        UpdateOrder();
    }

    internal void Swap(OutfitView view, int to)
    {
        int from = _outfits.IndexOf(view);
        if (from < 0 || to < 0 || to >= _outfits.Count || from == to) return;
        var other = _outfits[to];
        _outfits[to] = view;
        _outfits[from] = other;
        UpdateOrder();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OutfitView view }) Move(view, _outfits.IndexOf(view) - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OutfitView view }) Move(view, _outfits.IndexOf(view) + 1);
    }

    /// <summary>「交換」按鈕：列出其他位置，選一個就和那套對調。</summary>
    private void Swap_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: OutfitView view } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (int i = 0; i < _outfits.Count; i++)
        {
            if (_outfits[i] == view) continue;
            int target = i;
            var item = new MenuItem { Header = new TextBlock { Text = $"和 {_outfits[i].Title} 交換" } }; // 字串的話「_」會變成快速鍵
            item.Click += (_, _) => Swap(view, target);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ResetOrder_Click(object sender, RoutedEventArgs e) => ResetOrder();

    private void ResetOrder()
    {
        _outfits = new ObservableCollection<OutfitView>(_outfits.OrderBy(o => o.Index));
        OutfitList.ItemsSource = _outfits;
        UpdateOrder();
    }

    /// <summary>還沒套用的服裝順序：哪張卡、新順序（order[新位置] = 原本的服裝編號），以及給使用者看的說明。</summary>
    private sealed record PendingOrder(string CardName, string CardPath, string? OutDir, IReadOnlyList<int> Order, string Summary);

    /// <summary>目前調整過但還沒寫入的順序；沒改過時是 null。</summary>
    private PendingOrder? CurrentPending() =>
        IsReordered && _cardPath != null && _cardName != null
            ? new PendingOrder(_cardName, _cardPath, _outDir, _outfits.Select(o => o.Index).ToList(), OrderSummary())
            : null;

    /// <summary>服裝順序改過但還沒寫入卡片（關閉前要先問）。</summary>
    public bool HasPendingOrder => !_closeConfirmed && CurrentPending() != null;

    private async void ApplyOrder_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentPending() is not { } pending || ApplyMessage(pending, "要把新的服裝順序寫入卡片嗎？") is not var (msg, warn)) return;
        if (await Dialog.ShowAsync(this, msg, Title, MessageBoxButton.OKCancel, warn ? MessageBoxImage.Warning : MessageBoxImage.Question)
            != MessageBoxResult.OK) return;
        // 確認視窗開著時還能操作，以確認時看到的內容為準
        await WriteAndReload(pending);
    }

    /// <summary>確認寫入的訊息；卡片讀不到時顯示錯誤並傳回 null。warn 表示有不認得的外掛。</summary>
    private (string Message, bool Warn)? ApplyMessage(PendingOrder pending, string question)
    {
        string[] unknown;
        try
        {
            unknown = OutfitReorder.UnknownPlugins(File.ReadAllBytes(pending.CardPath)).ToArray();
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "無法讀取卡片：" + ex.Message, Title, MessageBoxImage.Warning);
            return null;
        }
        var msg = question + "\n\n" + pending.Summary +
                  "\n\n會直接改寫卡片檔案（作者、作品等所有位置的連結一起更新）。每套服裝連同飾品、妝容，以及 MoreAccessories、" +
                  "MaterialEditor、KCOX、ABMX 等外掛依服裝存的設定都會一起搬；寫入前會先確認換回原本的順序會得到和現在完全相同的檔案。";
        if (unknown.Length > 0)
            msg += "\n\n⚠ 下列外掛的資料不認得，不會跟著搬，換完之後它們的效果可能會套到別套服裝上：\n" + string.Join("\n", unknown);
        return (msg, unknown.Length > 0);
    }

    /// <summary>例如「1. 校服（校內） ← 原本第 4 套「泳裝」」，只列有動到的位置。</summary>
    private string OrderSummary() => string.Join("\n", _outfits
        .Select((o, i) => (o, i)).Where(x => x.o.Index != x.i)
        .Select(x => $"{x.i + 1}. {SlotName(x.i, x.o)} ← 原本第 {x.o.Index + 1} 套「{x.o.Name}」"));

    /// <summary>把順序寫入卡片；失敗時顯示錯誤並傳回 false。</summary>
    private bool Write(PendingOrder pending)
    {
        if (ApplyOrder == null) return false;
        try
        {
            ApplyOrder(pending.CardPath, pending.Order);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, $"「{pending.CardName}」的服裝順序寫入失敗：" + ex.Message, Title, MessageBoxImage.Warning);
            return false;
        }
        // 畫好的預覽圖照新順序搬過去，不用重畫
        if (pending.OutDir != null)
        {
            try
            {
                OutfitRenders.CopyReordered(pending.OutDir, OutfitRenders.OutputDir(pending.CardPath), pending.Order);
            }
            catch (Exception)
            {
                // 沒有就之後再畫
            }
        }
        return true;
    }

    /// <summary>寫入後，視窗還在顯示那張卡就重新讀取（清掉暫時的順序）。</summary>
    private async Task WriteAndReload(PendingOrder pending)
    {
        if (!Write(pending) || _cardPath != pending.CardPath) return;
        ResetOrder();
        _cardPath = null;
        await ShowCard(pending.CardName, pending.CardPath);
    }

    private Task<bool>? _confirmingClose;
    private bool _closeConfirmed;

    /// <summary>
    /// 關閉視窗（或主程式）前確認還沒套用的順序：寫入、不寫入，或取消（傳回 false，留在視窗）。
    /// 同時被要求好幾次時只問一次；確認過之後不再問。
    /// </summary>
    public Task<bool> ConfirmCloseAsync() =>
        _confirmingClose is { IsCompleted: false } asking ? asking : _confirmingClose = ConfirmClose();

    private async Task<bool> ConfirmClose()
    {
        if (HasPendingOrder && CurrentPending() is { } pending
            && ApplyMessage(pending, $"「{pending.CardName}」的服裝順序改過但還沒套用，要寫入卡片嗎？") is var (msg, warn))
        {
            var r = await Dialog.ShowAsync(this, msg, Title, MessageBoxButton.YesNoCancel,
                warn ? MessageBoxImage.Warning : MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes && !Write(CurrentPending() ?? pending)) return false;
        }
        _closeConfirmed = true;
        return true;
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
