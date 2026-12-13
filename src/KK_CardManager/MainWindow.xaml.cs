using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using KK_CardManager.Core;
using Microsoft.Win32;

namespace KK_CardManager;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty ThumbSizeProperty =
        DependencyProperty.Register(nameof(ThumbSize), typeof(double), typeof(MainWindow), new PropertyMetadata(96.0));

    /// <summary>縮圖高度。</summary>
    public double ThumbSize
    {
        get => (double)GetValue(ThumbSizeProperty);
        set => SetValue(ThumbSizeProperty, value);
    }

    private const double CardAspect = 252.0 / 352.0;

    private readonly Settings _settings = Settings.Load();
    private Library? _lib;
    private ObservableCollection<Card> _cards = [];
    private ListCollectionView? _view;
    private List<FilterNode> _filterRoots = [];
    private FilterNode? _filter;
    /// <summary>按住 Ctrl 加選的項目，清單顯示 <see cref="_filter"/> 和這些項目裡任一個有的卡片。</summary>
    private readonly List<FilterNode> _extraFilters = [];
    private readonly List<TagPicker> _pickers = [];
    private GridViewColumn? _thumbColumn;
    /// <summary>左側選到某個作者 / 作品時暫時藏起來的欄位，沒有時為 null；不寫進設定。</summary>
    private string? _redundantColumn;
    private string _sortKey = "imported";
    private bool _sortDesc = true;
    private int _loadVersion;
    private readonly LibraryCache _libCache = new();

    private SectionConfig Section => _settings.Section(_settings.CurrentSection);
    private string UserData => Path.Combine(_settings.GameRoot, "UserData");

    public MainWindow()
    {
        // InitializeComponent 設定 Slider 的 Minimum 時會把 Value 拉到 40 並觸發 ValueChanged，
        // 先把存檔的大小記下來，免得被蓋掉
        var thumbSize = _settings.ThumbnailSize;
        InitializeComponent();
        CardList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(Header_Click));
        CardList.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(CardList_MouseLeftButtonDown), true);
        CardList.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(CardList_MouseLeftButtonUp), true);
        Columns.Columns.CollectionChanged += Columns_CollectionChanged;
        ThumbSlider.Value = thumbSize;
        ThumbSize = _settings.ThumbnailSize = thumbSize;
        Card.NameMode = _settings.NameMode;
        NameModeBox.SelectedIndex = (int)_settings.NameMode;
        TreeSortBox.SelectedIndex = (int)_settings.TreeSortMode;
        RestoreWindowPlacement();
        InitGamePreview();
        // 定期把狀態寫回設定檔，程式當掉時也不會遺失這次的狀態（沒有變化就不寫）
        var autoSave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        autoSave.Tick += (_, _) =>
        {
            SaveWindowPlacement();
            try { _settings.Save(); }
            catch (Exception) { }
        };
        autoSave.Start();
    }

    private void RestoreWindowPlacement()
    {
        if (_settings.Window is not { Width: > 0, Height: > 0 } p) return;
        // 上次的位置如果已經不在任何螢幕範圍內（例如拔掉外接螢幕），就維持預設置中
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bounds = new Rect(p.Left, p.Top, p.Width, p.Height);
        if (!screen.IntersectsWith(bounds) || Rect.Intersect(screen, bounds) is { Width: < 100 } or { Height: < 50 }) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (p.Left, p.Top, p.Width, p.Height);
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement()
    {
        // 最大化或最小化時 Left/Top/Width/Height 不是一般狀態的值，改用 RestoreBounds
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.IsEmpty) return;
        _settings.Window = new WindowPlacement
        {
            Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height,
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    private void NameModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NameModeBox.SelectedIndex < 0) return;
        var mode = (NameMode)NameModeBox.SelectedIndex;
        if (mode == Card.NameMode) return;
        Card.NameMode = _settings.NameMode = mode;
        foreach (var c in _cards) c.NotifyDisplayName();
        if (_sortKey == "name") RefreshView();
    }

    private void TreeSortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TreeSortBox.SelectedIndex < 0) return;
        _settings.TreeSortMode = (TreeSortMode)TreeSortBox.SelectedIndex;
        FilterNode.Sort(_filterRoots, _settings.TreeSortMode);
        FilterTree.FindDescendant<ScrollViewer>()?.ScrollToTop();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SectionBox.ItemsSource = _settings.Sections;
        SectionBox.SelectedItem = Section; // 觸發載入
        if (!Directory.Exists(UserData)) ChooseGameRoot();
        // 要在 InstallGamePlugin 之前：外掛有更新時順便結束還開著舊版的背景遊戲
        StartGamePreview();
        InstallGamePlugin();
        _ = Task.Run(OutfitRenders.CleanupOldRenders);
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 服裝視窗有還沒套用的服裝順序時先問；主視窗關閉時擁有的視窗沒辦法自己取消關閉
        if (_outfitWindows.Values.FirstOrDefault(w => w.HasPendingOrder) is { } outfitWindow)
        {
            e.Cancel = true;
            outfitWindow.Activate();
            if (await outfitWindow.ConfirmCloseAsync()) Close();
            return;
        }
        SaveWindowPlacement();
        SaveSettings();
        // 產生預覽用的 CharaStudio 不用等閒置逾時，跟著關閉
        OutfitRenders.Quit();
        _previewTimer.Stop();
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) { Dialog.Show(this, "無法儲存設定：" + ex.Message, Title); }
    }

    #region 載入

    /// <param name="useCache">
    /// 資料夾沒有變動時直接用上次讀到的結果（切換區塊）；false 一定重新讀取（重新整理、改了設定或檔案之後）。
    /// </param>
    private async Task LoadSectionAsync(bool useCache = false)
    {
        var version = ++_loadVersion;
        var section = Section;
        TagBar.IsEnabled = false;

        if (!Directory.Exists(UserData))
        {
            SetLibrary(null);
            EmptyHint.Text = "請先按右上角「遊戲路徑…」選擇 Koikatsu 資料夾";
            EmptyHint.Visibility = Visibility.Visible;
            StatusText.Text = "";
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;
        if (useCache && _libCache.Find(section, UserData) is { } cached)
        {
            SetLibrary(cached);
            return;
        }

        StatusText.Text = $"讀取 {section.Name} 中…";
        var store = _libCache.Watch(section, UserData);
        Library lib;
        try
        {
            var userData = UserData;
            lib = await Task.Run(() =>
            {
                var l = Library.Load(section, userData);
                // 在程式外（遊戲裡、檔案總管）改過的卡記進歷史紀錄
                try { DetectExternal(l.Root, section.Name); }
                catch (Exception) { }
                return l;
            });
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) StatusText.Text = "讀取失敗：" + ex.Message;
            return;
        }
        store(lib); // 途中切走了也存起來，切回來不用再讀一次
        if (version != _loadVersion) return; // 讀取途中又切換了區塊
        SetLibrary(lib);
    }

    /// <summary>下次建左側樹時把舊節點 key 對應到新 key（類別改名後重新讀取時保留選取和展開狀態）。</summary>
    private Func<string, string>? _treeRemap;

    private void SetLibrary(Library? lib)
    {
        var selectedKeys = CardList.SelectedItems.Cast<Card>().Select(c => c.Key).ToHashSet();
        _lib = lib;
        _cards = new ObservableCollection<Card>(lib?.Cards ?? []);
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_cards);
        _view.Filter = FilterCard;
        CardList.ItemsSource = _view;

        // 先建欄位，才知道上次排序的欄位（最愛、tag 類別）這個區塊還有沒有
        (_sortKey, _sortDesc) = (Section.SortKey, Section.SortDesc);
        _redundantColumn = null; // 左側樹還沒建好，RefreshView 時再決定
        BuildColumns();
        if (!_allColumns.Any(c => c.Header is GridViewColumnHeader { Tag: string k } && k == _sortKey))
        {
            (_sortKey, _sortDesc) = ("imported", true);
            UpdateHeaders();
        }
        _view.CustomSort = new CardComparer(_sortKey, _sortDesc);
        BuildPickers();
        var remap = _treeRemap;
        _treeRemap = null;
        BuildTree(remap);
        RefreshView();

        foreach (var c in _cards.Where(c => selectedKeys.Contains(c.Key))) CardList.SelectedItems.Add(c);
        StartModCheck();
        StartSceneTimeRead();
        if (lib is { Errors.Count: > 0 })
            Dialog.Show(this, "以下檔案讀取失敗：\n" + string.Join("\n", lib.Errors.Take(20)), Title);
    }

    private bool _buildingColumns;

    private string? ColumnKey(GridViewColumn c) =>
        c == _thumbColumn ? "thumb" : (c.Header as GridViewColumnHeader)?.Tag as string;

    /// <summary>這個區塊所有的欄位（包含隱藏的），依預設順序。</summary>
    private List<GridViewColumn> _allColumns = [];

    /// <summary>使用者拖曳調整欄位順序時記下來；隱藏的欄位留在原本的位置（接在它原本前一個欄位後面）。</summary>
    private void Columns_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_buildingColumns || e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Move) return;
        var order = Columns.Columns.Select(ColumnKey).OfType<string>().ToList();
        var old = FullColumnOrder().Select(c => ColumnKey(c)!).ToList();
        for (int i = 0; i < old.Count; i++)
        {
            if (order.Contains(old[i])) continue;
            // 往前找原本排在它前面、現在還在清單裡的欄位，插在它後面；都沒有就放最前面
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                if (order.IndexOf(old[j]) is var p and >= 0)
                {
                    at = p + 1;
                    break;
                }
            }
            order.Insert(at, old[i]);
        }
        Section.ColumnOrder = order;
    }

    /// <summary>所有欄位（包含隱藏的）依記下的順序排列；沒記到的欄位維持預設的相對順序接在後面。</summary>
    private List<GridViewColumn> FullColumnOrder()
    {
        var order = Section.ColumnOrder;
        return _allColumns
            .Select((c, i) => (c, i))
            .OrderBy(x => order.IndexOf(ColumnKey(x.c) ?? "") is var p and >= 0 ? p : order.Count + x.i)
            .Select(x => x.c)
            .ToList();
    }

    private static string ColumnLabel(GridViewColumn c, string key) => key switch
    {
        "thumb" => "縮圖",
        "fav" => "最愛",
        _ => ((c.Header as GridViewColumnHeader)?.Content as string ?? key).TrimEnd(' ', '▲', '▼'),
    };

    /// <summary>欄位標題右鍵「編輯欄位…」：勾選要顯示的欄位。</summary>
    private async void EditColumns_Click(object sender, RoutedEventArgs e)
    {
        if (_allColumns.Count == 0) return;
        // 依目前畫面上的順序列出，隱藏的欄位排在它原本的位置
        var cols = FullColumnOrder().Select(c => (c, key: ColumnKey(c)!)).ToList();
        var section = Section;
        var result = await Dialog.ChecklistAsync(this, "勾選要顯示的欄位：", Title,
            cols.Select(x => (ColumnLabel(x.c, x.key), !section.HiddenColumns.Contains(x.key))).ToList());
        // 勾選時切換了區塊，欄位已經不一樣了
        if (result == null || Section != section) return;
        var hidden = section.HiddenColumns;
        if (!result.Any(v => v))
        {
            Dialog.Show(this, "至少要顯示一個欄位。", Title);
            return;
        }
        // 只改這個區塊有的欄位，其他區塊才有的（例如別的區塊的類別）保留原本的設定
        var keys = cols.Select(x => x.key).ToHashSet();
        Section.HiddenColumns = hidden.Where(k => !keys.Contains(k))
            .Concat(cols.Where((_, i) => !result[i]).Select(x => x.key)).ToList();
        BuildColumns();
        StartModCheck();
    }

    private void BuildColumns()
    {
        _buildingColumns = true;
        try
        {
            Columns.Columns.Clear();
            AddColumns();
            _allColumns = Columns.Columns.ToList();
            foreach (var col in _allColumns.Where(c => ColumnKey(c) is { } k
                         && (k == _redundantColumn || Section.HiddenColumns.Contains(k))))
                Columns.Columns.Remove(col);
            // 套用上次的寬度，並在使用者拉動時記下來（縮圖欄跟著縮圖大小，不記）
            var widths = Section.ColumnWidths;
            foreach (var col in Columns.Columns.Where(c => c != _thumbColumn))
            {
                if (ColumnKey(col) is not { } key) continue;
                if (widths.TryGetValue(key, out var w)) col.Width = w;
                ((System.ComponentModel.INotifyPropertyChanged)col).PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(GridViewColumn.Width) && !double.IsNaN(col.Width))
                        widths[key] = col.Width;
                };
            }
            // 依上次的順序排；新出現的欄位維持原本相對順序接在後面
            var order = Section.ColumnOrder;
            var sorted = Columns.Columns
                .Select((c, i) => (c, i))
                .OrderBy(x => order.IndexOf(ColumnKey(x.c) ?? "") is var p and >= 0 ? p : order.Count + x.i)
                .Select(x => x.c)
                .ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                int from = Columns.Columns.IndexOf(sorted[i]);
                if (from != i) Columns.Columns.Move(from, i);
            }
        }
        finally
        {
            _buildingColumns = false;
        }
        UpdateHeaders();
    }

    private void AddColumns()
    {
        _thumbColumn = new GridViewColumn
        {
            CellTemplate = (DataTemplate)Resources["ThumbTemplate"],
            Width = ThumbSize * CardAspect + 16,
        };
        Columns.Columns.Add(_thumbColumn);

        if (_lib?.FavoriteDir != null)
            Columns.Columns.Add(new GridViewColumn
            {
                Header = new GridViewColumnHeader { Content = "★", Tag = "fav", ToolTip = "最愛" },
                CellTemplate = (DataTemplate)Resources["StarTemplate"],
                Width = 48,
            });

        AddColumn("name", "名稱", new Binding(nameof(Card.DisplayName)), 420);
        if (_lib?.Section.CardType == CardType.Chara)
            AddColumn("game", "類型", new Binding(nameof(Card.GameText)), 70);
        Columns.Columns.Add(new GridViewColumn
        {
            Header = new GridViewColumnHeader
            {
                Content = "模組", Tag = "mods", HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = "和遊戲 mods 資料夾比對，卡片用到的模組是否都有安裝",
            },
            CellTemplate = (DataTemplate)Resources["ModsTemplate"],
            Width = 90,
        });
        if (_lib?.Section.CardType == CardType.Scene)
            AddColumn("scenetime", "場景時間", new Binding(nameof(Card.SceneTimeText)), 100);
        AddColumn("size", "大小", new Binding(nameof(Card.SizeText)), 90);
        AddColumn("modified", "最後修改", new Binding(nameof(Card.Modified)) { StringFormat = "yyyy/MM/dd HH:mm" }, 150);
        AddColumn("imported", "匯入時間", new Binding(nameof(Card.Imported)) { StringFormat = "yyyy/MM/dd HH:mm" }, 150);
        foreach (var cat in _lib?.Categories ?? [])
            AddColumn("cat:" + cat.Name, cat.Name, new Binding($"[{cat.Name}]"), 170);
    }

    private void AddColumn(string key, string header, Binding binding, double width) =>
        Columns.Columns.Add(new GridViewColumn
        {
            Header = new GridViewColumnHeader { Content = header, Tag = key, HorizontalContentAlignment = HorizontalAlignment.Left },
            DisplayMemberBinding = binding,
            Width = width,
        });

    private void BuildPickers()
    {
        _pickers.Clear();
        foreach (var cat in _lib?.Categories ?? [])
        {
            var p = new TagPicker(cat.Name, Overlay) { Margin = new Thickness(0, 0, 6, 0) };
            SetPickerItems(p);
            p.Toggled += Picker_Toggled;
            p.Opening += _ => _pickerCards = SelectedCards;
            p.Closed += Picker_Closed;
            _pickers.Add(p);
        }
        TagBar.ItemsSource = _pickers.ToList();
        UpdatePickerValues();
    }

    private void SetPickerItems(TagPicker p)
    {
        var lib = _lib!;
        p.SetItems(lib.Items[p.Category], i => lib.IsFavoriteItem(p.Category, i));
    }

    /// <summary>目前這棵樹的節點展開或收合時記下來；後來加進樹的節點也要掛上。</summary>
    private Action<FilterNode>? _watchExpanded;

    /// <summary>新增項目時只把新節點插進樹裡，不整棵重建（項目多時重建會卡一下）。</summary>
    private void AddTreeItems(CategoryConfig cat)
    {
        if (_lib == null || FilterNode.AddMissingItems(_filterRoots, _lib, cat) is not { } added)
        {
            BuildTree();
            return;
        }
        foreach (var n in added) _watchExpanded?.Invoke(n);
        ApplyTreeSearch();
        UpdateCounts();
    }

    /// <summary>重建左側篩選樹，保留展開狀態與目前選取的節點。</summary>
    /// <param name="remapKey">節點 key 有變（例如項目改名）時，把舊 key 對應到新 key。</param>
    private void BuildTree(Func<string, string>? remapKey = null)
    {
        remapKey ??= k => k;
        var old = _filterRoots.SelectMany(r => r.SelfAndDescendants()).ToList();
        var selectedKey = remapKey(_filter?.Key ?? Section.LastFilter ?? "all");
        var extraKeys = _extraFilters.Select(n => remapKey(n.Key)).ToList();
        _extraFilters.Clear();
        // 第一次建立（剛開啟或切換區塊）時用上次記下的展開狀態，沒記錄過就展開各類別
        var section = Section;
        HashSet<string>? expanded = old.Count > 0
            ? old.Where(n => n.IsExpanded).Select(n => remapKey(n.Key)).ToHashSet()
            : section.ExpandedNodes?.ToHashSet();

        var roots = _filterRoots = _lib == null ? [] : FilterNode.Build(_lib);
        var all = roots.SelectMany(r => r.SelfAndDescendants()).ToList();
        foreach (var n in all)
            n.IsExpanded = expanded?.Contains(n.Key) ?? n.Key.StartsWith("cat:");

        if (FindNodePath(_filterRoots, selectedKey) is { } path)
        {
            foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
            _filter = path[^1];
        }
        else _filter = all.FirstOrDefault();
        if (_filter != null)
        {
            _filter.IsSelected = true;
            Section.LastFilter = _filter.Key;
        }
        // 重建後加選的項目換成新節點，已經不存在的就放掉
        foreach (var key in extraKeys)
            if (FindNodePath(_filterRoots, key) is { } p && p[^1] != _filter && !_extraFilters.Contains(p[^1]))
                AddExtraFilter(p[^1]);

        // 展開或收合時記下來（用建立時的區塊和節點，避免切換區塊後舊節點寫到新區塊）
        void SaveExpanded() =>
            section.ExpandedNodes = roots.SelectMany(r => r.SelfAndDescendants())
                .Where(n => n.IsExpanded).Select(n => n.Key).ToList();
        if (all.Count > 0) SaveExpanded();
        _watchExpanded = n => n.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FilterNode.IsExpanded) && ReferenceEquals(_filterRoots, roots)) SaveExpanded();
        };
        foreach (var n in all) _watchExpanded(n);
        FilterTree.ItemsSource = _filterRoots;
        ApplyTreeSearch();
        UpdateCounts();
    }

    private int _modCheckVersion;
    private int _sceneTimeVersion;

    /// <summary>已安裝的模組可能變了（例如在模組檢查視窗按了重新整理），「模組」欄全部重新檢查。</summary>
    private void RecheckModColumn()
    {
        foreach (var c in _cards) c.MissingMods = null;
        StartModCheck();
    }

    /// <summary>
    /// 在背景檢查還沒檢查過的卡缺少哪些模組，結果顯示在「模組」欄；欄位隱藏時不檢查（要讀完整張卡，很花時間）。
    /// 已安裝的模組每次重新讀取區塊時重新掃描，所以裝了模組後按重新整理就會更新。
    /// </summary>
    private void StartModCheck()
    {
        // 先讓還在跑的檢查停下來（例如切換了區塊或把欄位隱藏）
        var version = ++_modCheckVersion;
        if (_lib == null || !Columns.Columns.Any(c => ColumnKey(c) == "mods")) return;
        var cards = _cards.Where(c => c.MissingMods == null && c.Paths.Count > 0).ToList();
        if (cards.Count == 0) return;
        var gameRoot = _settings.GameRoot;
        _ = Task.Run(() =>
        {
            Dictionary<string, InstalledMod> installed;
            try
            {
                installed = ModIndex.Scan(gameRoot);
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (version == _modCheckVersion) StatusText.Text = "無法檢查模組：" + ex.Message;
                });
                return;
            }
            Parallel.ForEach(cards, new ParallelOptions { MaxDegreeOfParallelism = 2 }, (card, state) =>
            {
                if (version != _modCheckVersion)
                {
                    state.Stop();
                    return;
                }
                var missing = CardModCache.Get(card.Paths[0]).Where(g => !installed.ContainsKey(g)).ToList();
                Dispatcher.BeginInvoke(() =>
                {
                    if (version == _modCheckVersion) card.MissingMods = missing;
                }, System.Windows.Threading.DispatcherPriority.Background);
            });
            CardModCache.Save();
            Dispatcher.BeginInvoke(() =>
            {
                // 依模組排序時，結果出來後重新排一次
                if (version == _modCheckVersion && _sortKey == "mods") RefreshView();
            }, System.Windows.Threading.DispatcherPriority.Background);
        });
    }

    /// <summary>
    /// 在背景讀還沒讀過的場景卡的場景時間，結果顯示在「場景時間」欄；沒有這一欄（其他區塊或欄位隱藏）時不讀。
    /// </summary>
    private void StartSceneTimeRead()
    {
        // 先讓還在跑的讀取停下來（例如切換了區塊或把欄位隱藏）
        var version = ++_sceneTimeVersion;
        if (_lib == null || !Columns.Columns.Any(c => ColumnKey(c) == "scenetime")) return;
        var cards = _cards.Where(c => !c.SceneTimeRead && c.Paths.Count > 0).ToList();
        if (cards.Count == 0) return;
        _ = Task.Run(() =>
        {
            int done = 0;
            Parallel.ForEach(cards, new ParallelOptions { MaxDegreeOfParallelism = 2 }, (card, state) =>
            {
                if (version != _sceneTimeVersion)
                {
                    state.Stop();
                    return;
                }
                var seconds = SceneTimeCache.Get(card.Paths[0]);
                Dispatcher.BeginInvoke(() =>
                {
                    if (version == _sceneTimeVersion) card.SetSceneTime(seconds);
                }, System.Windows.Threading.DispatcherPriority.Background);
                // 第一次讀大量卡片要好幾分鐘，中途就先存起來
                if (Interlocked.Increment(ref done) % 500 == 0) SceneTimeCache.Save();
            });
            SceneTimeCache.Save();
            Dispatcher.BeginInvoke(() =>
            {
                // 依場景時間排序時，結果出來後重新排一次
                if (version == _sceneTimeVersion && _sortKey == "scenetime") RefreshView();
            }, System.Windows.Threading.DispatcherPriority.Background);
        });
    }

    private void UpdateCounts()
    {
        if (_lib == null) return;
        FilterNode.UpdateCounts(_filterRoots, _lib, _cards);
        // 數量變了，依數量排序時順序也要跟著調整；依名稱排序時新加入的項目也要排好
        FilterNode.Sort(_filterRoots, _settings.TreeSortMode);
    }

    #endregion

    #region 篩選 / 排序

    private bool FilterCard(object o)
    {
        if (o is not Card c) return false;
        if (!MatchesFilter(c)) return false;
        var q = SearchBox.Text.Trim();
        return q.Length == 0
               || c.FileName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
               || (c.GameName?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false);
    }

    /// <summary>卡片在目前選取的節點（含按住 Ctrl 加選的項目）其中之一裡。</summary>
    private bool MatchesFilter(Card c) =>
        _filter == null || _filter.Match(c) || _extraFilters.Any(n => n.Match(c));

    private void AddExtraFilter(FilterNode node)
    {
        node.IsMultiSelected = true;
        _extraFilters.Add(node);
    }

    /// <summary>取消所有加選的項目，傳回原本有沒有加選。</summary>
    private bool ClearExtraFilters()
    {
        if (_extraFilters.Count == 0) return false;
        foreach (var n in _extraFilters) n.IsMultiSelected = false;
        _extraFilters.Clear();
        return true;
    }

    /// <summary>重新套用篩選與排序，保留選取與捲動位置。</summary>
    private void RefreshView()
    {
        if (_view == null) return;
        // 換了篩選，要藏的欄位可能不一樣
        // 同時看好幾個項目時，那個類別的欄位可以看出卡片在哪個項目，不藏
        var redundant = _extraFilters.Count > 0 ? null : _filter?.RedundantColumn;
        if (redundant != _redundantColumn)
        {
            _redundantColumn = redundant;
            BuildColumns();
        }
        var selected = CardList.SelectedItems.Cast<Card>().ToList();
        // 會被篩掉的先正常取消選取。直接 Refresh 的話它們的列還留著選取狀態，
        // 虛擬化回收給別張卡時會把那張卡也選起來，一次離開多張就會變成多選
        foreach (var c in selected.Where(c => !FilterCard(c))) CardList.SelectedItems.Remove(c);
        _view.Refresh();
        foreach (var c in selected.Where(_view.Contains)) CardList.SelectedItems.Add(c);
        // 等清單重新排版後再捲動；剛 Refresh 完虛擬化面板的狀態還是舊的，直接捲會丟例外
        if (CardList.SelectedItems.Count > 0 && CardList.SelectedItems[0] is Card first)
            Dispatcher.BeginInvoke(() =>
            {
                if (_view.Contains(first)) CardList.ScrollIntoView(first);
            }, System.Windows.Threading.DispatcherPriority.Loaded);

        if (_lib != null)
        {
            EmptyHint.Text = _cards.Count == 0 ? "把卡片拖到這裡匯入" : "";
            EmptyHint.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_lib == null || _view == null) return;
        StatusText.Text = $"{Section.Name}：共 {_cards.Count} 張，顯示 {_view.Count} 張，已選取 {CardList.SelectedItems.Count} 張"
                          + $"　　{_lib.Root}";
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string key } || _view == null) return;
        _sortDesc = key == _sortKey ? !_sortDesc : key is "size" or "modified" or "imported" or "mods" or "scenetime";
        _sortKey = key;
        (Section.SortKey, Section.SortDesc) = (_sortKey, _sortDesc);
        _view.CustomSort = new CardComparer(_sortKey, _sortDesc);
        UpdateHeaders();
        // 換了排序原本的位置就沒意義了，回到最上面
        CardList.FindDescendant<ScrollViewer>()?.ScrollToTop();
    }

    /// <summary>
    /// 把縮圖以外的欄位改成自動寬度，量完之後再固定成實際寬度，
    /// 這樣寬度會被記下來，也不會在捲動時一直跟著內容變寬。
    /// </summary>
    private void AutoFitColumns_Click(object sender, RoutedEventArgs e)
    {
        var cols = Columns.Columns.Where(c => c != _thumbColumn).ToList();
        foreach (var col in cols)
        {
            // 先設成目前寬度再設 NaN，確保寬度有變化、GridView 會重新量測
            col.Width = col.ActualWidth;
            col.Width = double.NaN;
        }
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var col in cols.Where(c => Columns.Columns.Contains(c)))
                col.Width = col.ActualWidth;
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateHeaders()
    {
        foreach (var col in Columns.Columns)
        {
            if (col.Header is not GridViewColumnHeader { Tag: string key } h) continue;
            var text = ((string)h.Content).TrimEnd(' ', '▲', '▼');
            h.Content = key == _sortKey ? $"{text} {(_sortDesc ? "▼" : "▲")}" : text;
        }
    }

    private void FilterTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FilterNode n) ChangeFilter(n);
    }

    /// <summary>
    /// 程式裡要選取節點時都走這裡：捲到畫面外的節點沒有容器，
    /// 只改 <see cref="FilterNode.IsSelected"/> 樹不會知道，清單不會跟著切換。
    /// </summary>
    private void SelectNode(FilterNode node)
    {
        ChangeFilter(node);
        node.IsSelected = true;
    }

    /// <summary>左側換到另一個節點：記進瀏覽歷史並重新篩選清單。</summary>
    private void ChangeFilter(FilterNode node)
    {
        // 同一個節點的容器重新建立時樹也會再通知一次，這時不能取消加選；再點一次目前節點在滑鼠事件裡處理
        if (node == _filter) return;
        // 一般點選（沒按 Ctrl）換到別的節點就只看那個節點
        ClearExtraFilters();
        if (_filter != null)
        {
            _backHistory.Push(_filter.Key);
            _forwardHistory.Clear();
            // 原本的節點沒有容器時樹不會幫它取消選取，之後捲到它會把選取搶回去
            _filter.IsSelected = false;
        }
        _filter = node;
        Section.LastFilter = node.Key;
        RefreshView();
    }

    private bool _treeFirstClick;

    /// <summary>
    /// 樹還沒有焦點時第一次點擊，WPF 會把焦點交給目前選取的節點並捲到它那裡，
    /// 例如剛開啟時點別的節點的展開箭頭，畫面卻跳到上次選取的節點；這次點擊不讓它捲動。
    /// </summary>
    private void FilterTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 點在展開節點底下的縮排空白時，不要選到上層的節點（和樹的空白處一樣什麼都不做）
        if ((e.OriginalSource as DependencyObject)?.FindAncestor<TreeViewItem>() != null
            && NodeRowAt(e.OriginalSource, e.GetPosition) == null)
        {
            _categoryDrag = null;
            e.Handled = true;
            return;
        }
        if (HandleTreeMultiSelectClick(e)) return;
        RecordCategoryDragStart(e);
        _pendingCategoryClick = null;
        // 按在其他分類上時先不選，放開時沒有拖曳才選；拖曳分類調整順序時清單不會先跳到那個分類
        if (_categoryDrag != null && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
            && NodeRowAt(e.OriginalSource, e.GetPosition) is { } pressed && pressed != _filter)
        {
            _pendingCategoryClick = pressed;
            e.Handled = true;
            return;
        }
        SuppressFirstClickScroll();
    }

    /// <summary>樹還沒有焦點時，這次點擊不讓樹捲到原本選取的節點。</summary>
    private void SuppressFirstClickScroll()
    {
        if (FilterTree.IsKeyboardFocusWithin) return;
        _treeFirstClick = true;
        Dispatcher.BeginInvoke(() => _treeFirstClick = false, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>按下時先不選的分類節點，放開時沒有拖曳就選它。</summary>
    private FilterNode? _pendingCategoryClick;

    private void FilterTree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingCategoryClick is not { } node) return;
        _pendingCategoryClick = null;
        _categoryDrag = null;
        if (!_filterRoots.Contains(node)) return;
        e.Handled = true;
        SuppressFirstClickScroll();
        SelectNode(node);
        (FilterTree.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem)?.Focus();
    }

    /// <summary>
    /// 按住 Ctrl 點項目時加選或取消加選，一次看好幾個項目的卡片；目前選取的不是項目時照一般點選。
    /// 沒按 Ctrl 再點一次目前選取的節點時樹的選取不會變，要在這裡取消加選。處理掉這次點擊時傳回 true。
    /// </summary>
    private bool HandleTreeMultiSelectClick(MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        // 點展開箭頭不算選取
        if (source?.FindAncestor<System.Windows.Controls.Primitives.ToggleButton>() != null) return false;
        if (NodeAt(e.OriginalSource) is not { } node) return false;

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            if (node == _filter && ClearExtraFilters()) RefreshView();
            return false;
        }
        if (!node.IsMultiSelectable || _filter is not { IsMultiSelectable: true }) return false;

        e.Handled = true;
        if (node == _filter) return true;
        if (_extraFilters.Remove(node)) node.IsMultiSelected = false;
        else AddExtraFilter(node);
        RefreshView();
        return true;
    }

    /// <summary>
    /// 按住 Ctrl 加選的項目也畫出選取時左邊那條豎槓（Fluent 樣板裡的 ActiveRectangle），名稱不反白。
    /// 樣板原本只在選取時顯示它，改成綁定選取或加選其中之一。
    /// </summary>
    private void FilterTreeItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TreeViewItem tvi
            || tvi.Template?.FindName("ActiveRectangle", tvi) is not FrameworkElement bar
            || BindingOperations.IsDataBound(bar, VisibilityProperty)) return;
        var binding = new MultiBinding { Converter = AnyTrueToVisibility.Instance };
        binding.Bindings.Add(new Binding(nameof(TreeViewItem.IsSelected)) { Source = tvi });
        binding.Bindings.Add(new Binding(nameof(FilterNode.IsMultiSelected)));
        bar.SetBinding(VisibilityProperty, binding);
    }

    private sealed class AnyTrueToVisibility : IMultiValueConverter
    {
        public static readonly AnyTrueToVisibility Instance = new();

        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            values.Any(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private bool _bringingIntoView;

    /// <summary>
    /// 捲到節點時只做垂直捲動：名稱很長的節點預設會往右捲到能看到整行，
    /// 改成用目前畫面左邊的位置重新要求一次，維持原本的水平位置。
    /// </summary>
    private void FilterTree_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_treeFirstClick)
        {
            e.Handled = true;
            return;
        }
        if (_bringingIntoView || e.TargetObject is not FrameworkElement target
            || target.FindAncestor<ScrollContentPresenter>() is not { } viewport) return;

        e.Handled = true;
        var rect = e.TargetRect.IsEmpty ? new Rect(0, 0, target.ActualWidth, target.ActualHeight) : e.TargetRect;
        var left = viewport.TranslatePoint(new Point(0, 0), target).X;
        _bringingIntoView = true;
        try
        {
            target.BringIntoView(new Rect(left, rect.Y, 1, rect.Height));
        }
        finally
        {
            _bringingIntoView = false;
        }
    }

    // 左側節點的瀏覽歷史（存 key，重建樹後節點物件會換掉）；切換區塊時清空
    private readonly Stack<string> _backHistory = new();
    private readonly Stack<string> _forwardHistory = new();

    /// <summary>滑鼠側鍵回到上一個 / 下一個左側節點。</summary>
    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) NavigateHistory(_backHistory, _forwardHistory);
        else if (e.ChangedButton == MouseButton.XButton2) NavigateHistory(_forwardHistory, _backHistory);
        else return;
        e.Handled = true;
    }

    private void NavigateHistory(Stack<string> from, Stack<string> to)
    {
        // 跳過已經不存在的節點（例如項目被刪除）
        while (from.TryPop(out var key))
        {
            if (FindNodePath(_filterRoots, key) is not { } path) continue;
            var node = path[^1];
            if (node == _filter) continue;
            if (_filter != null) to.Push(_filter.Key);
            ClearExtraFilters();
            foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
            // 先換掉 _filter，讓 SelectedItemChanged 不把這次切換記進歷史
            if (_filter != null) _filter.IsSelected = false;
            _filter = node;
            Section.LastFilter = node.Key;
            node.IsSelected = true;
            // 樹有焦點時捲到選取的節點；畫面外的節點沒有容器，樹自己捲不過去
            if (FilterTree.IsKeyboardFocusWithin) ScrollTreeTo(path);
            RefreshView();
            return;
        }
    }

    /// <summary>捲到樹裡的節點：樹是虛擬化的，要一層一層把容器建出來。</summary>
    private void ScrollTreeTo(IEnumerable<FilterNode> path)
    {
        ItemsControl parent = FilterTree;
        foreach (var node in path)
        {
            parent.UpdateLayout();
            if (parent.FindDescendant<VirtualizingStackPanel>() is not { } panel) return;
            if (parent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem)
            {
                panel.BringIndexIntoViewPublic(parent.Items.IndexOf(node));
                parent.UpdateLayout();
            }
            if (parent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem item) return;
            parent = item;
        }
        parent.BringIntoView();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshView();
    }

    /// <summary>搜尋框按 Esc 清空。</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
    }

    #endregion

    #region tag 樹搜尋

    // 開始搜尋前展開的節點，清空搜尋後還原
    private HashSet<string>? _expandedBeforeSearch;

    private void TreeSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        TreeSearchHint.Visibility = TreeSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyTreeSearch();
    }

    /// <summary>Esc 清空；Enter 選取第一個符合的節點；↓ 移到樹上。</summary>
    private void TreeSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && TreeSearchBox.Text.Length > 0)
            TreeSearchBox.Text = "";
        else if (e.Key == Key.Enter && TreeSearchBox.Text.Trim().Length > 0)
        {
            var q = TreeSearchBox.Text.Trim();
            var hit = _filterRoots.SelectMany(r => r.SelfAndDescendants()).FirstOrDefault(n => MatchesTreeSearch(n, q));
            if (hit != null) SelectNode(hit);
        }
        else if (e.Key == Key.Down)
        {
            if (FilterTree.ItemContainerGenerator.ContainerFromItem(_filter) is TreeViewItem tvi) tvi.Focus();
            else FilterTree.Focus();
        }
        else return;
        e.Handled = true;
    }

    private static bool MatchesTreeSearch(FilterNode n, string q) =>
        n.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase)
        || (n.Item?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false);

    /// <summary>
    /// 依 tag 樹搜尋框篩選節點：符合的節點、它的上層與它底下的節點都會顯示，
    /// 上層自動展開；清空時還原原本的展開狀態。
    /// </summary>
    private void ApplyTreeSearch()
    {
        var all = _filterRoots.SelectMany(r => r.SelfAndDescendants()).ToList();
        var q = TreeSearchBox.Text.Trim();
        if (q.Length == 0)
        {
            foreach (var n in all) n.IsVisible = true;
            if (_expandedBeforeSearch is { } expanded)
            {
                _expandedBeforeSearch = null;
                foreach (var n in all) n.IsExpanded = expanded.Contains(n.Key);
                // 搜尋時選到的節點要看得到
                if (_filter != null && FindNodePath(_filterRoots, _filter.Key) is { } path)
                    foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
            }
            return;
        }

        _expandedBeforeSearch ??= all.Where(n => n.IsExpanded).Select(n => n.Key).ToHashSet();
        foreach (var r in _filterRoots) Apply(r, false);

        // 回傳自己或底下是否有符合的節點
        bool Apply(FilterNode n, bool ancestorMatched)
        {
            bool self = MatchesTreeSearch(n, q);
            bool childMatched = false;
            foreach (var c in n.Children) childMatched |= Apply(c, ancestorMatched || self);
            n.IsVisible = self || childMatched || ancestorMatched;
            n.IsExpanded = childMatched;
            return self || childMatched;
        }
    }

    #endregion

    #region tag

    private List<Card> SelectedCards => CardList.SelectedItems.Cast<Card>().ToList();

    private double? _headerMarginRight;

    /// <summary>
    /// 欄位標題的可捲範圍比內容少一截，捲到最右邊時標題會停住、跟內容錯開；
    /// 在標題右邊補上少掉的寬度，讓標題永遠能跟內容捲到同一個位置。
    /// </summary>
    private void CardList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (CardList.FindDescendant<GridViewHeaderRowPresenter>() is not { } header) return;
        if (header.FindAncestor<ScrollViewer>() is not { } headerSv) return;
        if (e.OriginalSource is not ScrollViewer main || main == headerSv) return;

        var margin = header.Margin;
        _headerMarginRight ??= margin.Right;
        var added = margin.Right - _headerMarginRight.Value;
        var missing = Math.Max(0, main.ScrollableWidth - (headerSv.ScrollableWidth - added));
        if (Math.Abs(missing - added) < 0.5) return;

        header.Margin = new Thickness(margin.Left, margin.Top, _headerMarginRight.Value + missing, margin.Bottom);
        headerSv.UpdateLayout();
        headerSv.ScrollToHorizontalOffset(main.HorizontalOffset);
    }

    private void CardList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePickerValues();
        UpdateStatus();
    }

    /// <summary>
    /// tag 選單打開時要改的卡。勾了 tag 後卡片可能離開目前的篩選、選取被換掉，
    /// 所以打開時先記下來，關閉前都改這幾張。
    /// </summary>
    private List<Card>? _pickerCards;

    private void UpdatePickerValues()
    {
        var sel = _pickerCards ?? SelectedCards;
        TagBar.IsEnabled = sel.Count > 0;
        foreach (var p in _pickers)
            p.SetSelection(sel.Select(c => c.TagsOf(p.Category)).ToList());
    }

    private CategoryConfig CategoryOf(TagPicker picker) => _lib!.Categories.First(c => c.Name == picker.Category);

    private void Picker_Toggled(TagPicker picker, string item, bool add)
    {
        if (_lib == null) return;
        var lib = _lib;
        var cat = CategoryOf(picker);
        var cards = _pickerCards ?? SelectedCards;
        Record($"{(add ? "加上" : "拿掉")}{cat.Name}「{item.Replace('\\', '/')}」{CountText(cards)}", cards, () =>
            ChangeTags(cat, cards, c =>
            {
                if (add) lib.AddTag(c, cat, item);
                else lib.RemoveTag(c, cat, item);
            }, add));
    }

    private void Picker_Closed(TagPicker picker)
    {
        _pickerCards = null;
        UpdatePickerValues();
        SelectFirstVisibleIfNone();
    }

    /// <summary>右鍵「編輯 tag…」：顯示目前的 tag 可拿掉，也可在所有分類裡搜尋新增（每個分類可以多個），套用到所有選取的卡。</summary>
    private async void CardTag_Click(object sender, RoutedEventArgs e)
    {
        var cards = SelectedCards;
        if (_lib == null || cards.Count == 0) return;
        var lib = _lib;
        var win = new TagSearchWindow(lib, cards).Floating(this);
        await win.ShowAndWaitAsync();
        if (!win.Applied || !StillCurrent(lib, ref cards)) return;
        // 先記下卡片：第一個分類設完後卡片可能離開目前的篩選、選取被清掉
        Record("編輯 tag" + CountText(cards), cards, () =>
        {
            foreach (var g in win.Result.GroupBy(r => r.Category))
            {
                var changes = g.ToList();
                // 先加再拿，換項目時卡片不會先被放回未分類資料夾
                ChangeTags(g.Key, cards, c =>
                {
                    foreach (var (_, item, _) in changes.Where(x => x.Add)) lib.AddTag(c, g.Key, item);
                    foreach (var (_, item, _) in changes.Where(x => !x.Add)) lib.RemoveTag(c, g.Key, item);
                }, changes.Any(x => x.Add));
            }
        });
    }

    /// <summary>對每張卡做 tag 變更，再更新左側樹、選單和清單。</summary>
    private void ChangeTags(CategoryConfig cat, List<Card> cards, Action<Card> change, bool added)
    {
        if (_lib == null || cards.Count == 0) return;

        int itemCount = _lib.Items[cat.Name].Count;
        var errors = new List<string>();
        foreach (var c in cards)
        {
            try { change(c); }
            catch (Exception ex) { errors.Add($"{c.FileName}：{ex.Message}"); }
        }

        if (_lib.Items[cat.Name].Count != itemCount)
        {
            if (_pickers.FirstOrDefault(p => p.Category == cat.Name) is { } picker) SetPickerItems(picker);
            AddTreeItems(cat);
        }
        else
        {
            UpdateCounts();
        }
        RefreshView();
        UpdatePickerValues();
        if (added) GrowColumnToFit("cat:" + cat.Name);
        // 選單還開著時先不換選取，關閉時再選（換選取會把焦點移走、關掉選單）
        if (_pickerCards == null) SelectFirstVisibleIfNone();

        if (errors.Count > 0)
            Dialog.Show(this, "部分卡片設定失敗：\n" + string.Join("\n", errors.Take(20)), Title);
    }

    /// <summary>
    /// 選取的卡都離開目前的篩選（例如改了 tag）時，改選完整出現在畫面中的第一張，方便接著處理下一張。
    /// 等清單重新排版後再找，才拿得到新的位置。
    /// </summary>
    private void SelectFirstVisibleIfNone()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (CardList.SelectedItems.Count > 0 || CardList.Items.Count == 0) return;
            for (int i = 0; i < CardList.Items.Count; i++)
            {
                if (CardList.ItemContainerGenerator.ContainerFromIndex(i) is not ListViewItem row || !row.IsVisible) continue;
                // 從列往上找捲動區域（ListView 裡欄位標題也有自己的 ScrollContentPresenter，不能從上往下找）
                if (row.FindAncestor<ScrollContentPresenter>() is not { } viewport) continue;
                var bounds = row.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
                // 只選完整出現在畫面中的，被切到一部分的不算（選了會被捲到頂端對齊）
                if (bounds.Top < 0 || bounds.Bottom > viewport.ActualHeight) continue;
                CardList.SelectedItem = CardList.Items[i];
                if (IsActive) row.Focus();
                return;
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>欄位寬度容不下內容時自動加寬（只加寬、不縮窄），量法跟「調整所有欄位至最適大小」相同。</summary>
    private void GrowColumnToFit(string key)
    {
        if (Columns.Columns.FirstOrDefault(c => ColumnKey(c) == key) is not { } col) return;
        // 剛重建、還沒排版的欄位 ActualWidth 是 0，要用設定的寬度
        double old = double.IsNaN(col.Width) ? col.ActualWidth : col.Width;
        col.Width = old;
        col.Width = double.NaN;
        Dispatcher.BeginInvoke(() =>
        {
            if (Columns.Columns.Contains(col)) col.Width = Math.Max(old, col.ActualWidth);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    #endregion

    #region 最愛

    private void Star_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Card card }) return;
        _pendingSelect = null; // 保留多選，不要在放開後改成只選這張
        // 只切換點到的這張；要一起切換多張用右鍵選單或快捷鍵
        SetCardFavorite([card], !card.IsFavorite);
        e.Handled = true;
    }

    private void CardMenu_Opened(object sender, RoutedEventArgs e)
    {
        var sel = SelectedCards;
        CardFavMenu.IsEnabled = _lib?.FavoriteDir != null && sel.Count > 0;
        CardFavMenu.Header = sel.Count > 0 && sel.All(c => c.IsFavorite) ? "移除最愛" : "加入最愛";

        CardTestMenu.IsEnabled = _lib != null && sel.Count > 0;
        CardTestMenu.Header = sel.Count > 0 && sel.All(c => c.InTest) ? "移出新的卡片" : "新增到新的卡片";
        CardTagMenu.IsEnabled = _lib != null && sel.Count > 0 && _lib.Categories.Count > 0;
        CardRenameFileMenu.IsEnabled = _lib != null && sel.Count == 1;
        CardRenameCharaMenu.IsEnabled = _lib != null && sel.Count == 1 && sel[0].GameName != null;
        var url = sel.FirstOrDefault()?.Url;
        CardOpenUrlMenu.IsEnabled = url != null;
        CardOpenUrlMenu.Header = SiteUrl.OpenMenuHeader(url);
        CardEditUrlMenu.IsEnabled = _lib != null && sel.Count > 0;
        // 只顯示選取的卡能用的方向：KK 卡只有「轉成 KKS 卡」，KKS 卡只有「轉成 KK 卡」，兩種都有就兩個都顯示
        bool chara = _lib?.Section.CardType == CardType.Chara;
        CardToKKMenu.Visibility = chara && sel.Any(c => c.IsSunshine) ? Visibility.Visible : Visibility.Collapsed;
        CardToKKSMenu.Visibility = chara && sel.Any(c => c.GameName != null && !c.IsSunshine) ? Visibility.Visible : Visibility.Collapsed;
        CardOutfitMenu.Visibility = chara ? Visibility.Visible : Visibility.Collapsed;
        CardOutfitMenu.IsEnabled = sel.Count == 1 && sel[0].GameName != null;

        if (sender is ContextMenu menu) BuildFindMenu(menu, sel.FirstOrDefault());
    }

    private const string FindMenuTag = "find";

    /// <summary>
    /// 在右鍵選單「新增 tag…」下面加入「尋找相同作者 / 作品…」，依類別產生。
    /// 設定可選擇全部放在第一層，或合併成一個「尋找相同」二級選單。
    /// </summary>
    private void BuildFindMenu(ContextMenu menu, Card? card)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, FindMenuTag)).ToList())
            menu.Items.Remove(old);
        if (_lib == null || card == null || _lib.Categories.Count == 0) return;

        var entries = new List<MenuItem>();
        foreach (var cat in _lib.Categories)
        {
            var tags = card.TagsOf(cat.Name);
            if (tags.Count == 0)
            {
                entries.Add(new MenuItem { Header = $"{cat.Name}（未設定）", IsEnabled = false });
                continue;
            }
            foreach (var t in tags)
            {
                var (c, item) = (cat, t);
                var mi = new MenuItem { Header = $"{cat.Name}「{t.Replace('\\', '/')}」" };
                mi.Click += (_, _) => FindItem(c, item);
                entries.Add(mi);
            }
        }

        var items = new List<FrameworkElement>();
        if (_settings.NestFindMenu)
        {
            var parent = new MenuItem { Header = "尋找相同" };
            foreach (var en in entries) parent.Items.Add(en);
            items.Add(parent);
        }
        else
        {
            foreach (var en in entries)
            {
                en.Header = "尋找相同" + en.Header;
                items.Add(en);
            }
        }
        items.Add(new Separator());

        // 放在「新增 tag…」後面
        int start = menu.Items.IndexOf(CardTagMenu) + 1;
        for (int i = 0; i < items.Count; i++)
        {
            items[i].Tag = FindMenuTag;
            menu.Items.Insert(start + i, items[i]);
        }
    }

    /// <summary>左側切到該項目，清單只顯示同一個作者 / 作品的卡。</summary>
    private void FindItem(CategoryConfig cat, string item)
    {
        var key = $"item:{cat.Name}:{item}";
        var path = FindNodePath(_filterRoots, key);
        if (path == null) return;
        foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
        SearchBox.Text = "";
        SelectNode(path[^1]);
    }

    private static List<FilterNode>? FindNodePath(IEnumerable<FilterNode> nodes, string key)
    {
        foreach (var n in nodes)
        {
            if (n.Key == key) return [n];
            if (FindNodePath(n.Children, key) is { } sub)
            {
                sub.Insert(0, n);
                return sub;
            }
        }
        return null;
    }

    private void CardTest_Click(object sender, RoutedEventArgs e) => ToggleSelectedTest();

    private void ToggleSelectedTest()
    {
        var sel = SelectedCards;
        if (_lib == null || sel.Count == 0) return;
        bool inTest = !sel.All(c => c.InTest);
        var lib = _lib;
        Record($"{(inTest ? "新增到" : "移出")}{lib.Section.InboxFolder}{CountText(sel)}", sel,
            () => ApplyToCards(sel, c => lib.SetInTest(c, inTest)));
    }

    /// <summary>對每張卡執行操作，最後更新計數與清單，失敗的集中顯示。</summary>
    private void ApplyToCards(List<Card> cards, Action<Card> action)
    {
        var errors = new List<string>();
        foreach (var c in cards)
        {
            try { action(c); }
            catch (Exception ex) { errors.Add($"{c.FileName}：{ex.Message}"); }
        }
        UpdateCounts();
        RefreshView();
        if (errors.Count > 0)
            Dialog.Show(this, "部分卡片設定失敗：\n" + string.Join("\n", errors.Take(20)), Title);
    }

    private void CardFav_Click(object sender, RoutedEventArgs e) => ToggleSelectedFavorite();

    private void ToggleSelectedFavorite()
    {
        var sel = SelectedCards;
        if (sel.Count > 0 && _lib?.FavoriteDir != null) SetCardFavorite(sel, !sel.All(c => c.IsFavorite));
    }

    private void SetCardFavorite(List<Card> cards, bool favorite)
    {
        if (_lib is not { } lib) return;
        Record($"{(favorite ? "加入最愛" : "移除最愛")}{CountText(cards)}", cards,
            () => ApplyToCards(cards, c => lib.SetCardFavorite(c, favorite)));
    }

    private FilterNode? _menuNode;

    private void FilterTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 右鍵只記下點到的節點，不改變目前的篩選
        _menuNode = NodeRowAt(e.OriginalSource, e.GetPosition);
    }

    /// <summary>
    /// 點到的節點。點在展開節點底下、子項目左邊的縮排空白（不在任何一列上）時為 null，
    /// 當成樹的空白處，免得被當成點到上層的分類。
    /// </summary>
    private static FilterNode? NodeRowAt(object source, Func<IInputElement, Point> position)
    {
        if ((source as DependencyObject)?.FindAncestor<TreeViewItem>() is not { DataContext: FilterNode node } item) return null;
        if (item.IsExpanded && item.FindDescendant<ItemsPresenter>() is { } children
            && position(item).Y >= children.TranslatePoint(new Point(0, 0), item).Y)
            return null;
        return node;
    }

    /// <summary>左側樹的類別（大分類）節點對應的類別設定；其他節點傳回 null。</summary>
    private CategoryConfig? CategoryNodeConfig(FilterNode? node) =>
        node is { Category: null } && node.Key.StartsWith("cat:")
            ? _lib?.Categories.FirstOrDefault(c => "cat:" + c.Name == node.Key)
            : null;

    /// <summary>右鍵選單只顯示點到的節點能用的選項，一個都沒有就不開。</summary>
    private void FilterTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 用鍵盤（Shift+F10、選單鍵）開的選單沒有經過右鍵按下，用目前選取的節點，不沿用上次右鍵點到的
        if (e.CursorLeft < 0 || e.CursorTop < 0) _menuNode = FilterTree.SelectedItem as FilterNode;
        var node = _menuNode;
        var lib = _lib;
        bool isItem = node is { Category: not null, Item: not null } && lib != null;
        var cat = CategoryNodeConfig(node);

        static void Show(UIElement el, bool visible) => el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        // 點在空白處時只有「新增分類」；子分類可以加在類別底下，也可以加在項目底下
        bool canAdd = node == null ? lib != null : isItem || cat != null;
        Show(ItemAddMenu, canAdd);
        if (canAdd) ItemAddMenu.Header = node == null ? "新增分類…" : $"在「{node.Label}」新增子分類…";
        bool canFav = isItem && lib!.FavoriteDir != null;
        Show(ItemFavMenu, canFav);
        if (canFav)
            ItemFavMenu.Header = lib!.IsFavoriteItem(node!.Category!.Name, node.Item!)
                ? $"把「{node.Label}」移出最愛"
                : $"把「{node.Label}」加入最愛";
        Show(ItemOpenMenu, (isItem || cat != null) && Directory.Exists(MenuNodeDir()));
        bool canRename = isItem || cat != null;
        Show(ItemRenameMenu, canRename);
        if (canRename) ItemRenameMenu.Header = $"重新命名「{node!.Label}」…";
        var url = isItem ? lib!.GetItemUrl(node!.Category!, node.Item!) : null;
        Show(ItemOpenUrlMenu, url != null);
        ItemOpenUrlMenu.Header = SiteUrl.OpenMenuHeader(url);
        Show(ItemEditUrlMenu, isItem);
        bool canDelete = isItem || cat != null;
        Show(ItemMenuSeparator, canDelete);
        Show(ItemDeleteMenu, canDelete);
        if (canDelete) ItemDeleteMenu.Header = isItem ? $"刪除「{node!.Label}」…" : $"刪除分類「{cat!.Name}」…";

        if (FilterTree.ContextMenu.Items.OfType<MenuItem>().All(m => m.Visibility != Visibility.Visible))
            e.Handled = true;
    }

    /// <summary>右鍵點到的項目或類別節點對應的資料夾。</summary>
    private string? MenuNodeDir() =>
        _lib == null ? null
        : _menuNode is { Category: { } cat, Item: { } item } ? Path.Combine(_lib.CategoryDir(cat), item)
        : CategoryNodeConfig(_menuNode) is { } c ? _lib.CategoryDir(c)
        : null;

    private async void ItemAdd_Click(object sender, RoutedEventArgs e)
    {
        var node = _menuNode;
        if (node == null)
        {
            await AddCategoryAsync();
            return;
        }
        if (_lib == null || (node.Category ?? CategoryNodeConfig(node)) is not { } cat) return;
        var lib = _lib;
        var parent = node.Item;
        var where = parent == null ? cat.Name : $"{cat.Name}「{parent.Replace('\\', '/')}」";
        var name = await Dialog.InputAsync(this, $"在{where}底下新增子分類：", Title, "");
        if (string.IsNullOrWhiteSpace(name) || _lib != lib || (parent != null && !ItemStillExists(lib, cat, parent))) return;

        string? item = null;
        try
        {
            Record($"在{where}新增子分類「{name.Trim()}」", [], () => item = lib.CreateItem(cat, parent, name),
                dirs: [lib.CategoryDir(cat)]);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "新增失敗：" + ex.Message, Title, MessageBoxImage.Warning);
            return;
        }
        if (item == null) return;

        foreach (var p in _pickers) SetPickerItems(p);
        UpdatePickerValues();
        AddTreeItems(cat);
        // 展開上層並捲到新的子分類，不改變目前的篩選
        if (FindNodePath(_filterRoots, $"item:{cat.Name}:{item}") is { } path)
        {
            foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
            ScrollTreeTo(path);
        }
    }

    private async Task AddCategoryAsync()
    {
        if (_lib is not { } lib) return;
        var name = await Dialog.InputAsync(this, $"在{lib.Section.Name}新增分類：", Title, "");
        if (string.IsNullOrWhiteSpace(name) || _lib != lib) return;

        CategoryConfig cat;
        try
        {
            cat = lib.AddCategory(name);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "新增失敗：" + ex.Message, Title, MessageBoxImage.Warning);
            return;
        }
        await ReloadAfterCategoryChangeAsync();
        if (FindNodePath(_filterRoots, "cat:" + cat.Name) is { } path)
        {
            path[^1].IsExpanded = true;
            ScrollTreeTo(path);
        }
    }

    private async Task DeleteCategoryAsync(CategoryConfig cat)
    {
        if (_lib is not { } lib) return;
        var msg = $"要刪除分類「{cat.Name}」嗎？\n\n只會從清單拿掉，資料夾和裡面的卡片都不會刪除。\n"
                  + (cat.Folder.Equals(cat.Name, StringComparison.OrdinalIgnoreCase)
                      ? "之後新增同名的分類就會回來。"
                      : $"它用的是{(cat.Folder.Length == 0 ? "區塊根目錄" : $"「{cat.Folder}」資料夾")}，和分類名稱不同，刪掉後沒辦法在程式裡加回來。");
        if (await Dialog.ShowAsync(this, msg, Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK
            || _lib != lib || !lib.Categories.Contains(cat))
            return;
        lib.RemoveCategory(cat);
        await ReloadAfterCategoryChangeAsync();
    }

    private async void ItemDelete_Click(object sender, RoutedEventArgs e)
    {
        if (CategoryNodeConfig(_menuNode) is { } category)
        {
            await DeleteCategoryAsync(category);
            return;
        }
        if (_lib == null || _menuNode is not { Category: { } cat, Item: { } item }) return;
        var lib = _lib;
        var all = _lib.CardsInItem(cat, item);
        var only = _lib.CardsOnlyInItem(cat, item);
        var display = item.Replace('\\', '/');
        var msg = $"要刪除{cat.Name}「{display}」嗎？\n\n"
                  + $"裡面（含子資料夾）有 {all.Count} 張卡，會拿掉它們的這個 tag。";
        if (only.Count > 0)
            msg += $"\n其中 {only.Count} 張沒有其他位置，會放回 {_lib.Section.InboxFolder}。";
        if (_lib.IsFavoriteItem(cat.Name, item))
            msg += "\n它目前是最愛項目，最愛資料夾裡的 junction 也會一起刪除。";
        msg += "\n\n最後會刪除這個資料夾。";
        if (await Dialog.ShowAsync(this, msg, Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK
            || !ItemStillExists(lib, cat, item))
            return;

        try
        {
            List<string> leftover = [];
            Record($"刪除{cat.Name}「{display}」", lib.CardsInItem(cat, item), () => leftover = lib.DeleteItem(cat, item),
                dirs: [lib.CategoryDir(cat)]);
            if (leftover.Count > 0)
                Dialog.Show(this,
                    "資料夾裡還有其他檔案，所以保留了資料夾：\n" + string.Join("\n", leftover.Take(20)), Title);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "刪除失敗：" + ex.Message, Title);
        }
        RefreshTreeItem(cat, item);
        RefreshView();
    }

    /// <summary>
    /// 刪除或改名項目後只更新樹上相關的節點，不整棵重建（重建會捲回最上面，項目多時也會卡一下）：
    /// 拿掉舊項目和底下子項目的節點，依項目清單補回還在的 / 改名後的節點。
    /// 展開狀態和選取用 remapKey 對應到新節點；選取的節點不見了就改選原本的上一層。
    /// </summary>
    private void RefreshTreeItem(CategoryConfig cat, string item, Func<string, string>? remapKey = null)
    {
        if (_lib == null) return;
        foreach (var p in _pickers) SetPickerItems(p);
        UpdatePickerValues();
        remapKey ??= k => k;
        var catNode = _filterRoots.FirstOrDefault(r => r.Key == "cat:" + cat.Name);
        var top = catNode?.SelfAndDescendants().FirstOrDefault(n => n.Item?.Equals(item, StringComparison.OrdinalIgnoreCase) == true);
        var parent = top == null ? null : catNode!.SelfAndDescendants().FirstOrDefault(n => n.Children.Contains(top));
        if (catNode == null || top == null || parent == null)
        {
            BuildPickers();
            BuildTree(remapKey);
            return;
        }

        var expanded = top.SelfAndDescendants()
            .Where(n => n.IsExpanded).Select(n => remapKey(n.Key)).ToHashSet();
        var oldFilter = _filter;
        parent.Children.Remove(top);
        var added = FilterNode.AddMissingItems(_filterRoots, _lib, cat) ?? [];
        foreach (var n in added)
        {
            n.IsExpanded = expanded.Contains(n.Key);
            _watchExpanded?.Invoke(n);
        }
        ApplyTreeSearch();
        UpdateCounts();

        // 被換掉的加選項目：改名的換成新節點，刪掉的放掉
        bool InTree(FilterNode n) => _filterRoots.Any(r => r.SelfAndDescendants().Contains(n));
        var stale = _extraFilters.Where(n => !InTree(n)).ToList();
        foreach (var n in stale)
        {
            _extraFilters.Remove(n);
            n.IsMultiSelected = false;
            if (FindNodePath(_filterRoots, remapKey(n.Key)) is { } p && p[^1] != _filter && !_extraFilters.Contains(p[^1]))
                AddExtraFilter(p[^1]);
        }
        if (stale.Count > 0) RefreshView();

        if (oldFilter == null || InTree(oldFilter)) return;
        // 選取的節點被換掉了：改名的選新節點，刪掉的選上一層（不記進瀏覽歷史，舊節點已經不在）
        var path = FindNodePath(_filterRoots, remapKey(oldFilter.Key));
        var next = path?[^1] ?? parent;
        if (path != null) foreach (var n in path.Take(path.Count - 1)) n.IsExpanded = true;
        _filter = next;
        Section.LastFilter = next.Key;
        next.IsSelected = true;
    }

    private async void ItemRename_Click(object sender, RoutedEventArgs e)
    {
        if (CategoryNodeConfig(_menuNode) is { } category)
        {
            await RenameCategoryAsync(category);
            return;
        }
        if (_lib == null || _menuNode is not { Category: { } cat, Item: { } item }) return;
        var lib = _lib;
        var sep = item.LastIndexOf('\\');
        var name = sep < 0 ? item : item[(sep + 1)..];
        var input = await Dialog.InputAsync(this, $"把{cat.Name}「{item.Replace('\\', '/')}」改名為：", Title, name);
        if (input == null || input.Trim() == name || !ItemStillExists(lib, cat, item)) return;

        string newItem;
        List<string> favErrors;
        try
        {
            // 備份失敗時 Record 不會做動作，renamed 留在 null
            string? renamed = null;
            List<string> errors = [];
            Record($"把{cat.Name}「{item.Replace('\\', '/')}」改名為「{input.Trim()}」", lib.CardsInItem(cat, item),
                () => (renamed, errors) = lib.RenameItem(cat, item, input), dirs: [lib.CategoryDir(cat)]);
            if (renamed == null) return;
            newItem = renamed;
            favErrors = errors;
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "改名失敗：" + ex.Message, Title, MessageBoxImage.Warning);
            return;
        }

        // 樹節點的 key 含有項目路徑，改名後把選取和展開狀態對應到新名稱
        string Remap(string key)
        {
            var prefix = $"item:{cat.Name}:";
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) return key;
            var it = key[prefix.Length..];
            return it.Equals(item, StringComparison.OrdinalIgnoreCase)
                || it.StartsWith(item + "\\", StringComparison.OrdinalIgnoreCase)
                ? prefix + newItem + it[item.Length..]
                : key;
        }
        RefreshTreeItem(cat, item, Remap);
        RefreshView();

        if (favErrors.Count > 0)
            Dialog.Show(this, "改名完成，但以下最愛項目無法重建，請重新加入最愛：\n" + string.Join("\n", favErrors), Title);
    }

    private void ItemFav_Click(object sender, RoutedEventArgs e)
    {
        if (_lib == null || _menuNode is not { Category: { } cat, Item: { } item }) return;
        try
        {
            var lib = _lib;
            bool fav = !lib.IsFavoriteItem(cat.Name, item);
            Record($"把{cat.Name}「{item.Replace('\\', '/')}」{(fav ? "加入" : "移出")}最愛", [],
                () => lib.SetItemFavorite(cat, item, fav), dirs: [lib.ItemFavoriteDir(cat)]);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, ex.Message, Title);
        }
        foreach (var p in _pickers) SetPickerItems(p);
        UpdateFavoriteTreeItems();
    }

    /// <summary>最愛項目有變時只更新項目前面的星星和置頂順序，捲動位置和其他節點都不動。</summary>
    private void UpdateFavoriteTreeItems()
    {
        if (_lib == null) return;
        FilterNode.UpdateFavoriteMarks(_filterRoots, _lib);
        UpdateCounts(); // 會依最愛重新排序
    }

    private void ItemOpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_lib == null || _menuNode is not { Category: { } cat, Item: { } item }) return;
        OpenUrl(_lib.GetItemUrl(cat, item));
    }

    private async void ItemEditUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_lib == null || _menuNode is not { Category: { } cat, Item: { } item }) return;
        var lib = _lib;
        var input = await Dialog.InputAsync(this, $"{cat.Name}「{item.Replace('\\', '/')}」的網站（留空代表清除）：", Title,
            lib.GetItemUrl(cat, item) ?? "");
        if (input == null || !ItemStillExists(lib, cat, item)) return;
        try
        {
            Record($"設定{cat.Name}「{item.Replace('\\', '/')}」的網站", [], () => lib.SetItemUrl(cat, item, input),
                dirs: [Path.Combine(lib.CategoryDir(cat), item)]);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "設定網站失敗：" + ex.Message, Title, MessageBoxImage.Warning);
        }
    }

    private void ItemOpen_Click(object sender, RoutedEventArgs e)
    {
        if (MenuNodeDir() is not { } dir || !Directory.Exists(dir)) return;
        OpenInFileManager(dir, select: false);
    }

    #endregion

    #region 匯入

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _lib != null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_lib == null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var lib = _lib;
        // 放在左側樹的節點上時加到那個節點，否則加到目前瀏覽的節點
        var dropNode = NodeAt(e.OriginalSource);
        SetDropNode(null);

        IsEnabled = false;
        StatusText.Text = "匯入中…";
        // 匯入和加到節點記成同一個動作
        var rec = _history.Begin("匯入", lib.Section.Name, lib.Root).Track(lib);
        var (results, skipped) = await Task.Run(() =>
        {
            var files = paths.SelectMany(p => Directory.Exists(p)
                    ? Directory.EnumerateFiles(p, "*.png", SearchOption.AllDirectories)
                    : [p])
                .Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var res = new List<(Card Card, bool IsNew)>();
            var skip = new List<string>();
            foreach (var f in files)
            {
                try
                {
                    var type = CardReader.Read(f).Type;
                    if (type != lib.Section.CardType)
                    {
                        skip.Add($"{Path.GetFileName(f)}：不是{lib.Section.Name}的卡片");
                        continue;
                    }
                    var r = lib.Import(f);
                    if (r.IsNew) rec.Created(r.Card);
                    res.Add(r);
                }
                catch (Exception ex)
                {
                    skip.Add($"{Path.GetFileName(f)}：{ex.Message}");
                }
            }
            return (res, skip);
        });
        IsEnabled = true;
        if (lib != _lib)
        {
            Commit(rec);
            return;
        }

        var newCards = results.Where(r => r.IsNew).Select(r => r.Card).Distinct().ToList();
        foreach (var card in newCards) _cards.Add(card);
        if (newCards.Count > 0)
        {
            StartModCheck();
            StartSceneTimeRead();
        }
        UpdateCounts();

        // 新卡直接加到目前瀏覽的項目（或最愛卡片）裡
        var target = dropNode ?? _filter;
        bool addedToTarget;
        _recorder = rec;
        try
        {
            addedToTarget = target != null && newCards.Count > 0 && AddCardsToNode(target, newCards);
        }
        finally
        {
            _recorder = null;
            rec.Description = $"匯入 {newCards.Count} 張卡" + (newCards.Count == 1 ? $"「{newCards[0].FileName}」" : "");
            Commit(rec);
        }
        // 放在別的節點上時切過去，才看得到剛匯入的卡
        if (addedToTarget && target != _filter && FindNodePath(_filterRoots, target!.Key) is { } targetPath)
        {
            foreach (var n in targetPath.Take(targetPath.Count - 1)) n.IsExpanded = true;
            SelectNode(targetPath[^1]);
        }

        // 匯入的卡如果被目前的篩選擋住，就切回全部
        var imported = results.Select(r => r.Card).Distinct().ToList();
        if (_filter != null && imported.Any(c => !MatchesFilter(c))) SelectNode(_filterRoots.First());
        if (imported.Count > 0) SearchBox.Text = "";
        CardList.SelectedItems.Clear();
        RefreshView();
        foreach (var c in imported) CardList.SelectedItems.Add(c);
        if (imported.Count > 0) CardList.ScrollIntoView(imported[0]);
        CardList.Focus();

        int added = results.Count(r => r.IsNew);
        var msg = $"匯入 {added} 張";
        if (addedToTarget) msg += $"（已加入「{target!.Label}」）";
        if (results.Count - added > 0) msg += $"，{results.Count - added} 張已經在收藏裡（已選取）";
        StatusText.Text = msg;
        if (skipped.Count > 0)
            Dialog.Show(this, msg + $"，略過 {skipped.Count} 個檔案：\n" + string.Join("\n", skipped.Take(20)), Title);
    }

    /// <summary>節點是否能直接把卡片加進去：項目節點加上該項目的 tag，「最愛卡片」設為最愛。</summary>
    private bool CanAddCardsToNode(FilterNode node) =>
        _lib != null && (node is { Category: not null, Item: not null } || (node.Key == "fav" && _lib.FavoriteDir != null));

    /// <summary>把卡片加到節點代表的項目或最愛卡片裡；節點不能加卡時回傳 false。</summary>
    private bool AddCardsToNode(FilterNode node, List<Card> cards)
    {
        if (!CanAddCardsToNode(node) || cards.Count == 0) return false;
        var lib = _lib!;
        if (node is { Category: { } cat, Item: { } item })
            Record($"加上{cat.Name}「{item.Replace('\\', '/')}」{CountText(cards)}", cards,
                () => ChangeTags(cat, cards, c => lib.AddTag(c, cat, item), true));
        else
            SetCardFavorite(cards, true);
        return true;
    }

    /// <summary>
    /// 左側選的節點屬於哪個類別：項目節點連項目一起回傳，類別本身或「（未設定）」項目是 null；
    /// 不屬於任何類別（全部、最愛等）時類別是 null。
    /// </summary>
    private (CategoryConfig? Cat, string? Item) ScopeOf(FilterNode node)
    {
        if (_lib == null) return (null, null);
        if (node is { Category: { } cat, Item: { } item }) return (cat, item);
        var name = node.Key.StartsWith("cat:") ? node.Key["cat:".Length..]
            : node.Key.StartsWith("none:") ? node.Key["none:".Length..]
            : null;
        return (name == null ? null : _lib.Categories.FirstOrDefault(c => c.Name == name), null);
    }

    /// <summary>目前檢視的節點（含按住 Ctrl 加選的項目）各自屬於哪個類別，見 <see cref="ScopeOf"/>。</summary>
    private List<(CategoryConfig? Cat, string? Item, bool IsCategory)> FilterScopes() =>
        _filter == null ? []
        : _extraFilters.Prepend(_filter)
            .Select(n => ScopeOf(n) is var (c, i) ? (c, i, n.Key.StartsWith("cat:")) : default)
            .ToList();

    /// <summary>
    /// 拖卡片放到項目節點時是換掉 tag 還是多加一個：和目前檢視的節點（含加選的）同一個類別時預設換掉，
    /// 不同類別時預設加上；按著 Ctrl 反過來。最愛卡片和其他節點一律是加上。
    /// </summary>
    private bool DropMoves(FilterNode node, DragDropKeyStates keys)
    {
        if (node.Category is not { } cat || node.Item == null) return false;
        bool sameCategory = FilterScopes().Any(s => s.Cat?.Name == cat.Name);
        return sameCategory != keys.HasFlag(DragDropKeyStates.ControlKey);
    }

    /// <summary>
    /// 把卡片在節點的類別裡換到這個項目：拿掉目前檢視的項目和加選的項目（檢視整個類別時拿掉該類別所有其他項目），加上新項目。
    /// </summary>
    private void MoveCardsToNode(FilterNode node, List<Card> cards)
    {
        if (_lib == null || node is not { Category: { } cat, Item: { } item } || cards.Count == 0) return;
        var lib = _lib;
        var scopes = FilterScopes().Where(s => s.Cat?.Name == cat.Name).ToList();
        // 沒在看這個類別（按 Ctrl 換 tag）或看的是整個類別時，換掉這個類別所有其他 tag
        IReadOnlyCollection<string>? from = scopes.Count == 0 || scopes.Any(s => s.IsCategory)
            ? null
            : scopes.Where(s => s.Item != null).Select(s => s.Item!).ToList();
        Record($"移到{cat.Name}「{item.Replace('\\', '/')}」{CountText(cards)}", cards,
            () => ChangeTags(cat, cards, c => lib.MoveTag(c, cat, from, item), true));
    }

    #endregion

    #region 拖曳分類調整順序

    /// <summary>拖曳分類用的資料格式，內容是 CategoryConfig。</summary>
    private const string CategoryFormat = "KK_CardManager.Category";

    private (Point Start, CategoryConfig Cat)? _categoryDrag;

    private void RecordCategoryDragStart(MouseButtonEventArgs e)
    {
        _categoryDrag = null;
        var source = e.OriginalSource as DependencyObject;
        // 按展開箭頭不算
        if (source?.FindAncestor<System.Windows.Controls.Primitives.ToggleButton>() != null) return;
        if (CategoryNodeConfig(NodeRowAt(e.OriginalSource, e.GetPosition)) is { } cat)
            _categoryDrag = (e.GetPosition(FilterTree), cat);
    }

    private void FilterTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_categoryDrag is not var (start, cat)) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            // 在樹外面放開的，不算點擊
            _categoryDrag = null;
            _pendingCategoryClick = null;
            return;
        }
        var d = e.GetPosition(FilterTree) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _categoryDrag = null;
        _pendingCategoryClick = null;
        DragDrop.DoDragDrop(FilterTree, new DataObject(CategoryFormat, cat), DragDropEffects.Move);
        SetDropNode(null);
    }

    /// <summary>
    /// 拖曳分類時離滑鼠最近、畫面上看得到的分類間隔（分類在樹上的上下緣），和插入線要畫在哪個節點的上緣或下緣。
    /// 滑鼠在分類區外面一小段內也算，太遠或是放回原位時為 null。間隔的編號見 <see cref="Library.MoveCategory"/>。
    /// </summary>
    private (int Slot, FilterNode Node, bool After)? CategorySlotAt(DragEventArgs e, CategoryConfig dragged)
    {
        if (_lib == null) return null;
        var cats = _lib.Categories;
        var y = e.GetPosition(FilterTree).Y;
        var edges = new Dictionary<int, (double Y, FilterNode Node, bool After)>();
        double first = double.MaxValue, last = double.MinValue;
        for (int i = 0; i < cats.Count; i++)
        {
            if (_filterRoots.FirstOrDefault(r => r.Key == "cat:" + cats[i].Name) is not { } node
                || FilterTree.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem { IsVisible: true } item)
                continue;
            var top = item.TranslatePoint(new Point(0, 0), FilterTree).Y;
            var bottom = top + item.ActualHeight;
            first = Math.Min(first, top);
            last = Math.Max(last, bottom);
            // 兩個分類之間的間隔線畫在下面那個的上緣
            edges[i] = (top, node, false);
            edges.TryAdd(i + 1, (bottom, node, true));
        }
        const double margin = 16;
        if (edges.Count == 0 || y < first - margin || y > last + margin) return null;
        // 捲到畫面外的間隔不算，免得線畫在看不到的地方
        var slot = edges.Where(kv => kv.Value.Y >= 0 && kv.Value.Y <= FilterTree.ActualHeight)
            .OrderBy(kv => Math.Abs(kv.Value.Y - y)).Select(kv => (int?)kv.Key).FirstOrDefault();
        int from = cats.ToList().IndexOf(dragged);
        if (slot is not { } s || from < 0 || s == from || s == from + 1) return null;
        return (s, edges[s].Node, edges[s].After);
    }

    private void MoveCategory(CategoryConfig cat, int slot)
    {
        if (_lib == null || !_lib.Categories.Contains(cat)) return;
        _lib.MoveCategory(cat, slot);
        SaveSettings();
        var offset = FilterTree.FindDescendant<ScrollViewer>()?.VerticalOffset ?? 0;
        BuildColumns();
        BuildPickers();
        BuildTree();
        FilterTree.UpdateLayout();
        FilterTree.FindDescendant<ScrollViewer>()?.ScrollToVerticalOffset(offset);
    }

    #endregion

    #region 拖曳卡片到左側樹

    /// <summary>程式內拖曳卡片用的資料格式，內容是 List&lt;Card&gt;。</summary>
    private const string CardsFormat = "KK_CardManager.Cards";

    private Point? _dragStart;

    /// <summary>多選時按在已選取的卡上先不改選取（才能一起拖走），放開時沒有拖曳才改成只選這張。</summary>
    private Card? _pendingSelect;

    private void CardList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _pendingSelect = null;
        if ((e.OriginalSource as DependencyObject)?.FindAncestor<ListViewItem>() is not { DataContext: Card card } row) return;
        _dragStart = e.GetPosition(CardList);
        var mods = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift);
        if (mods == ModifierKeys.None)
            _shiftBase.Clear();
        else if (mods == ModifierKeys.Control)
        {
            // Ctrl 點擊會把起點移到這張，之前選的卡記下來，之後 Shift 點擊時保留
            _shiftBase = CardList.SelectedItems.Cast<Card>().Where(c => c != card).ToHashSet();
        }
        else if (mods == ModifierKeys.Shift)
        {
            // 這段期間用其他方式取消選取的卡（鍵盤、篩選等）就不再保留
            _shiftBase.IntersectWith(CardList.SelectedItems.Cast<Card>());
        }
        if (e.ClickCount == 1 && row.IsSelected && CardList.SelectedItems.Count > 1 && mods == ModifierKeys.None)
        {
            _pendingSelect = card;
            row.Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Ctrl 點擊前已選的卡。WPF 的 Shift 點擊會清掉其他選取只留起點到這張的範圍，
    /// 這裡在 Shift 點擊後把它們加回去，例如點 1、Ctrl 點 3、Shift 點 5 會選 1、3、4、5。
    /// </summary>
    private HashSet<Card> _shiftBase = [];

    private void CardList_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.Shift) return;
        foreach (var c in _shiftBase)
            if (!CardList.SelectedItems.Contains(c) && _view?.Contains(c) == true)
                CardList.SelectedItems.Add(c);
    }

    private void CardList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        if (_pendingSelect is not { } card) return;
        _pendingSelect = null;
        CardList.SelectedItems.Clear();
        CardList.SelectedItem = card;
    }

    private void CardList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStart = null;
            return;
        }
        var d = e.GetPosition(CardList) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _dragStart = null;
        _pendingSelect = null;
        var cards = SelectedCards;
        if (_lib == null || cards.Count == 0) return;
        // 清單按下時會抓住滑鼠做範圍選取，先放掉，拖曳中才不會一直改選取
        Mouse.Capture(null);
        DragDrop.DoDragDrop(CardList, new DataObject(CardsFormat, cards), DragDropEffects.Copy | DragDropEffects.Move);
        SetDropNode(null);
    }

    /// <summary>
    /// 拖曳中的游標：換 tag（移動）時維持一般箭頭，多加 tag（複製）時用系統帶 + 號的複製游標，
    /// 和 Windows 檔案總管按 Ctrl 拖曳一樣；不能放的地方用系統的禁止游標。
    /// </summary>
    private void CardList_GiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        if (!e.Effects.HasFlag(DragDropEffects.Move)) return;
        e.UseDefaultCursors = false;
        Mouse.SetCursor(Cursors.Arrow);
        e.Handled = true;
    }

    private static FilterNode? NodeAt(object source) =>
        (source as DependencyObject)?.FindAncestor<TreeViewItem>()?.DataContext as FilterNode;

    private FilterNode? _dropNode;
    private DateTime _dropHoverSince;

    /// <summary>標示拖曳經過的節點。</summary>
    private void SetDropNode(FilterNode? node)
    {
        if (node == null) ShowInsertLine(null, false);
        if (node == _dropNode) return;
        if (_dropNode != null) _dropNode.IsDropTarget = false;
        _dropNode = node;
        _dropHoverSince = DateTime.Now;
        if (node != null) node.IsDropTarget = true;
    }

    private InsertionAdorner? _insertLine;
    private (FilterNode? Node, bool After) _insertAt;

    /// <summary>拖曳分類時在落點畫插入線；node 為 null 時拿掉。</summary>
    private void ShowInsertLine(FilterNode? node, bool after)
    {
        if (_insertAt == (node, after) && (node == null || _insertLine != null)) return;
        _insertAt = (node, after);
        if (_insertLine != null)
        {
            System.Windows.Documents.AdornerLayer.GetAdornerLayer(_insertLine.AdornedElement)?.Remove(_insertLine);
            _insertLine = null;
        }
        if (node == null || FilterTree.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem item
            || System.Windows.Documents.AdornerLayer.GetAdornerLayer(item) is not { } layer)
            return;
        var brush = TryFindResource("AccentFillColorDefaultBrush") as System.Windows.Media.Brush ?? SystemColors.HighlightBrush;
        _insertLine = new InsertionAdorner(item, after, brush);
        layer.Add(_insertLine);
    }

    private void FilterTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(CategoryFormat) is CategoryConfig dragged)
        {
            // 只畫插入線，不反白目標分類（反白看起來像要放進分類裡）
            var slot = CategorySlotAt(e, dragged);
            ShowInsertLine(slot?.Node, slot?.After ?? false);
            AutoScrollTree(e);
            e.Effects = slot != null ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            return;
        }
        bool cards = e.Data.GetDataPresent(CardsFormat);
        bool files = _lib != null && e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!cards && !files) return;

        var node = NodeAt(e.OriginalSource);
        bool canAdd = node != null && CanAddCardsToNode(node);
        SetDropNode(canAdd ? node : null);
        // 停在收合的節點上一下就展開
        if (node is { IsExpanded: false, Children.Count: > 0 } && node == _dropNode
            && DateTime.Now - _dropHoverSince > TimeSpan.FromMilliseconds(700))
            node.IsExpanded = true;
        AutoScrollTree(e);

        // 拖檔案進來在哪裡都能匯入；拖卡片只能放在能加卡的節點上，換 tag 時是移動、多加 tag 時是複製
        e.Effects = !cards ? DragDropEffects.Copy
            : !canAdd ? DragDropEffects.None
            : DropMoves(node!, e.KeyStates) ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>拖到樹的上下邊緣時自動捲動。</summary>
    private void AutoScrollTree(DragEventArgs e)
    {
        if (FilterTree.FindDescendant<ScrollViewer>() is not { } sv) return;
        const double edge = 24, step = 12;
        var y = e.GetPosition(sv).Y;
        if (y < edge) sv.ScrollToVerticalOffset(sv.VerticalOffset - step);
        else if (y > sv.ActualHeight - edge) sv.ScrollToVerticalOffset(sv.VerticalOffset + step);
    }

    private void FilterTree_DragLeave(object sender, DragEventArgs e)
    {
        // 在樹裡面從一個元素移到另一個元素也會觸發，真的離開樹才取消標示
        var p = e.GetPosition(FilterTree);
        if (p.X < 0 || p.Y < 0 || p.X >= FilterTree.ActualWidth || p.Y >= FilterTree.ActualHeight) SetDropNode(null);
    }

    private void FilterTree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(CategoryFormat) is CategoryConfig dragged)
        {
            e.Handled = true;
            var slot = CategorySlotAt(e, dragged);
            SetDropNode(null);
            if (slot != null) MoveCategory(dragged, slot.Value.Slot);
            return;
        }
        // 從外面拖進來的檔案交給視窗的匯入處理
        if (e.Data.GetData(CardsFormat) is not List<Card> cards) return;
        e.Handled = true;
        SetDropNode(null);
        cards = cards.Where(_cards.Contains).ToList();
        if (NodeAt(e.OriginalSource) is not { } node || !CanAddCardsToNode(node) || cards.Count == 0) return;
        if (DropMoves(node, e.KeyStates))
        {
            MoveCardsToNode(node, cards);
            StatusText.Text = $"已把 {cards.Count} 張卡移到「{node.Label}」";
        }
        else if (AddCardsToNode(node, cards))
            StatusText.Text = $"已把 {cards.Count} 張卡加入「{node.Label}」";
    }

    #endregion

    #region 其他操作

    private void OpenLocation_Click(object sender, RoutedEventArgs e) => OpenLocation(SelectedCards.FirstOrDefault());

    private void CardOpenUrl_Click(object sender, RoutedEventArgs e) => OpenUrl(SelectedCards.FirstOrDefault()?.Url);

    /// <summary>開著的服裝視窗，每張卡一個。</summary>
    private readonly Dictionary<FileKey, OutfitWindow> _outfitWindows = [];

    /// <summary>右鍵「檢視服裝…」：開一個視窗列出這張角色卡每套服裝用到的衣服；這張卡已經開著時切到那個視窗。</summary>
    private async void ViewOutfits_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCards is not [{ Paths.Count: > 0 } card]) return;
        if (_outfitWindows.TryGetValue(card.Key, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var last = _outfitWindows.Values.LastOrDefault(w => w.IsVisible);
        var window = new OutfitWindow(_settings.GameRoot) { ApplyOrder = ReorderOutfits }.Floating(this);
        if (last != null)
        {
            // 疊在上一個視窗的右下方，不會整個蓋住
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = last.Left + 30;
            window.Top = last.Top + 30;
        }
        _outfitWindows[card.Key] = window;
        window.Closed += (_, _) => _outfitWindows.Remove(card.Key);
        window.Show();
        await window.ShowCard(card.TitleName, card.Paths[0]);
    }

    /// <summary>服裝視窗按「套用順序」：重排卡片的服裝並更新清單。</summary>
    private void ReorderOutfits(string path, IReadOnlyList<int> order)
    {
        var card = _lib?.Cards.FirstOrDefault(c => c.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException("找不到這張卡片");
        var lib = _lib!;
        Record($"調整服裝順序「{card.FileName}」", [card], () => lib.ReorderOutfits(card, order), content: true);
        RefreshView();
        StatusText.Text = $"已調整「{card.DisplayName}」的服裝順序";
    }

    private bool _checkingMods;

    /// <summary>右鍵「檢查模組…」：讀選取卡片用到的 Sideloader 模組，和遊戲 mods 資料夾比對，列出缺少與已安裝的模組。</summary>
    private async void CheckMods_Click(object sender, RoutedEventArgs e)
    {
        var cards = SelectedCards;
        if (cards.Count == 0 || _checkingMods) return;
        _checkingMods = true;
        var gameRoot = _settings.GameRoot;
        var progress = new Progress<string>(s => StatusText.Text = s);
        StatusText.Text = "掃描模組中…";
        try
        {
            var (used, installedCount) = await Task.Run(() => ModCheckWindow.Check(cards, gameRoot, progress));
            UpdateStatus();
            if (used.Count == 0)
            {
                Dialog.Show(this, $"檢查了 {cards.Count} 張卡，都沒有用到模組。", Title, MessageBoxImage.Information);
                return;
            }
            var win = new ModCheckWindow(cards, gameRoot, used, installedCount).Floating(this);
            win.Refreshed += RecheckModColumn;
            win.Show();
        }
        catch (Exception ex)
        {
            UpdateStatus();
            Dialog.Show(this, "檢查模組失敗：" + ex.Message, Title, MessageBoxImage.Warning);
        }
        finally
        {
            _checkingMods = false;
        }
    }

    /// <summary>右鍵「編輯網站…」：套用到所有選取的卡，預設顯示第一張的網址。</summary>
    private async void CardEditUrl_Click(object sender, RoutedEventArgs e)
    {
        var cards = SelectedCards;
        if (_lib == null || cards.Count == 0) return;
        var lib = _lib;
        var title = Card.WindowTitle("編輯網站", cards);
        var target = cards.Count == 1 ? $"「{cards[0].DisplayName}」" : $"選取的 {cards.Count} 張卡";
        var input = await Dialog.InputAsync(this, $"{target}的網站（留空代表清除）：", title, cards[0].Url ?? "");
        if (input == null || !StillCurrent(lib, ref cards)) return;

        var errors = new List<string>();
        string? invalid = null;
        Record("設定網站" + CountText(cards), cards, () =>
        {
            foreach (var c in cards)
            {
                try
                {
                    lib.SetCardUrl(c, input);
                }
                catch (InvalidOperationException ex)
                {
                    invalid = ex.Message;
                    return;
                }
                catch (Exception ex)
                {
                    errors.Add($"{c.FileName}：{ex.Message}");
                }
            }
        });
        if (invalid != null)
        {
            Dialog.Show(this, invalid, title, MessageBoxImage.Warning);
            return;
        }
        if (errors.Count > 0)
            Dialog.Show(this, "部分卡片設定網站失敗：\n" + string.Join("\n", errors.Take(20)), title);
    }

    private void OpenUrl(string? url)
    {
        if (url == null || !SiteUrl.IsWebUrl(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "無法開啟網站：" + ex.Message, Title);
        }
    }

    private void CardList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 連按星星只是切換最愛，不開檔案位置
        if (e.OriginalSource is FrameworkElement { Tag: "Star" }) return;
        if (e.OriginalSource is FrameworkElement { DataContext: Card c }) OpenLocation(c);
    }

    private void OpenLocation(Card? card)
    {
        if (card == null || card.Paths.Count == 0) return;
        // 依左側目前選的篩選決定開哪個位置，例如在 new 裡就開 new、在某作者底下就開作者資料夾
        var dir = PreferredDir(_filter);
        var path = (dir == null ? null : card.Paths.FirstOrDefault(p => IsUnder(p, dir))) ?? card.Paths[0];
        OpenInFileManager(path, select: true);
    }

    /// <summary>左側篩選節點對應的資料夾；「全部」等沒有對應資料夾的節點回傳 null。</summary>
    private string? PreferredDir(FilterNode? node)
    {
        if (_lib == null || node == null) return null;
        if (node is { Category: { } cat, Item: { } item }) return Path.Combine(_lib.CategoryDir(cat), item);
        if (node.Key == "test") return _lib.InboxDir;
        if (node.Key == "fav") return _lib.FavoriteDir;
        if (node.Key.StartsWith("cat:"))
            return _lib.Categories.FirstOrDefault(c => "cat:" + c.Name == node.Key) is { Folder.Length: > 0 } c
                ? _lib.CategoryDir(c)
                : null;
        return null;
    }

    private static bool IsUnder(string path, string dir) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string? className, string? windowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;

    /// <summary>用預設檔案管理器開啟資料夾；select 為 true 時開啟檔案所在資料夾並選取該檔案。</summary>
    private static void OpenInFileManager(string path, bool select)
    {
        var dopusrt = FindDopusRt();
        if (dopusrt == null)
        {
            Process.Start("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\"");
            return;
        }
        var rt = Process.Start(dopusrt, $"/cmd Go \"{path}\" NEWTAB");
        if (rt != null) _ = BringOpusToFrontAsync(rt);
    }

    /// <summary>
    /// Opus 用現有視窗開啟時不會自己跳到前面，而背景的 dopus.exe 也拿不到前景權，
    /// 所以等它切換完資料夾後，由目前在前景的本程式把 Opus 視窗拉上來。
    /// </summary>
    private static async Task BringOpusToFrontAsync(Process rt)
    {
        using (rt)
        using (var cts = new CancellationTokenSource(2000))
        {
            try { await rt.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
        }
        nint hwnd = 0;
        // 沒有開著的 Opus 視窗時會新開一個，等它出現
        for (int i = 0; i < 30 && hwnd == 0; i++)
        {
            hwnd = FindWindow("dopus.lister", null);
            if (hwnd == 0) await Task.Delay(100);
        }
        if (hwnd == 0) return;
        await Task.Delay(100);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    /// <summary>有安裝 Directory Opus 並設為預設資料夾開啟方式時，回傳 dopusrt.exe 路徑。</summary>
    private static string? FindDopusRt()
    {
        // Opus 取代檔案總管時會把 Folder（部分設定是 Directory）的預設動作改成 openindopus
        bool isDefault = new[] { @"Folder\shell", @"Directory\shell" }.Any(k =>
            Registry.ClassesRoot.OpenSubKey(k)?.GetValue(null) is string verb
            && verb.Contains("dopus", StringComparison.OrdinalIgnoreCase));
        if (!isDefault) return null;
        var dopus = Registry.LocalMachine
            .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\dopus.exe")?.GetValue(null) as string;
        if (string.IsNullOrEmpty(dopus)) return null;
        var rt = Path.Combine(Path.GetDirectoryName(dopus.Trim('"'))!, "dopusrt.exe");
        return File.Exists(rt) ? rt : null;
    }

    private void CardRenameFile_Click(object sender, RoutedEventArgs e) => RenameSelectedFile();

    private async void RenameSelectedFile()
    {
        if (_lib == null || SelectedCards is not [var card]) return;
        var lib = _lib;
        var title = Card.WindowTitle("重新命名檔案", [card]);
        var name = Path.GetFileNameWithoutExtension(card.FileName);
        var input = await Dialog.InputAsync(this, $"把「{card.FileName}」改名為：", title, name);
        if (input == null || !CardStillExists(lib, card)) return;
        // 開著時可能已經從別的地方改過名了，跟現在的檔名比
        if (input.Trim() == Path.GetFileNameWithoutExtension(card.FileName)) return;
        try
        {
            var old = card.FileName;
            Record($"把「{old}」改名為「{input.Trim()}」", [card], () => lib.RenameFile(card, input));
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "改名失敗：" + ex.Message, title, MessageBoxImage.Warning);
            return;
        }
        RefreshView();
    }

    private async void CardRenameChara_Click(object sender, RoutedEventArgs e)
    {
        if (_lib == null || SelectedCards is not [var card] || card.GameName == null) return;
        var lib = _lib;
        var title = Card.WindowTitle("修改角色名稱", [card]);
        string last, first;
        try
        {
            (last, first) = CharaCardEditor.Read(card.Paths[0]);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, ex.Message, title, MessageBoxImage.Warning);
            return;
        }
        var input = await Dialog.InputFieldsAsync(this, $"修改「{card.FileName}」的角色名稱（會直接改寫卡片檔案）：", title,
            [("姓", last), ("名", first)]);
        if (input == null || (input[0].Trim() == last && input[1].Trim() == first) || !CardStillExists(lib, card)) return;
        try
        {
            Record($"修改角色名稱「{card.FileName}」", [card], () => lib.RenameChara(card, input[0], input[1]), content: true);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "修改失敗：" + ex.Message, title, MessageBoxImage.Warning);
            return;
        }
        RefreshView();
    }

    private void CardToKK_Click(object sender, RoutedEventArgs e) => ConvertSelected(toSunshine: false);

    private void CardToKKS_Click(object sender, RoutedEventArgs e) => ConvertSelected(toSunshine: true);

    /// <summary>
    /// 右鍵「轉成 KK 卡…」/「轉成 KKS 卡…」：把選取的卡直接改寫成另一個遊戲的卡。
    /// 只改卡片標記和 Parameter 版本，來回轉換會得到和原本完全相同的檔案。
    /// </summary>
    private async void ConvertSelected(bool toSunshine)
    {
        var cards = SelectedCards.Where(c => c.GameName != null && c.IsSunshine != toSunshine).ToList();
        if (_lib == null || cards.Count == 0) return;
        var lib = _lib;
        var (from, to) = toSunshine ? ("KK", "KKS") : ("KKS", "KK");
        var title = Card.WindowTitle($"轉成 {to} 卡", cards);
        var target = cards.Count == 1 ? $"「{cards[0].DisplayName}」" : $"{cards.Count} 張 {from} 卡";
        var msg = $"要把{target}轉成 {to} 卡嗎？\n\n"
                  + "會直接改寫卡片檔案（作者、作品等所有位置的連結一起更新），只改卡片標記和 Parameter 版本，"
                  + $"外觀、服裝和外掛資料都不變；之後再轉回 {from} 卡會得到和現在完全相同的檔案。";
        msg += toSunshine
            ? "\n\nKK 遊戲讀 KKS 卡時會跳過 Parameter（姓名、個性、聲音等都變成預設值）。"
            : "\n\n用到 KKS 才有的原版物件或模組的部位，在 KK 裡可能會顯示不出來。";
        if (await Dialog.ShowAsync(this, msg, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK
            || !StillCurrent(lib, ref cards)) return;
        // 確認時可能已經轉過了
        cards = cards.Where(c => c.IsSunshine != toSunshine).ToList();

        var errors = new List<string>();
        Record($"轉成 {to} 卡{CountText(cards)}", cards, () =>
        {
            foreach (var c in cards)
            {
                try { lib.ConvertGame(c, toSunshine); }
                catch (Exception ex) { errors.Add($"{c.FileName}：{ex.Message}"); }
            }
        }, content: true);
        UpdateCounts();
        RefreshView();
        StatusText.Text = $"已把 {cards.Count - errors.Count} 張卡轉成 {to} 卡";
        if (errors.Count > 0)
            Dialog.Show(this, "部分卡片轉換失敗：\n" + string.Join("\n", errors.Take(20)), title);
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private async void DeleteSelected()
    {
        var cards = SelectedCards;
        if (_lib == null || cards.Count == 0) return;
        var lib = _lib;
        var title = Card.WindowTitle("刪除", cards);
        var r = await Dialog.ShowAsync(this,
            $"要把 {cards.Count} 張卡片（包含作者、作品等所有位置的連結）移到資源回收筒嗎？",
            title, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK || !StillCurrent(lib, ref cards)) return;

        var errors = new List<string>();
        Record("刪除" + CountText(cards), cards, () =>
        {
            foreach (var c in cards)
            {
                try
                {
                    lib.Delete(c);
                    _cards.Remove(c);
                }
                catch (Exception ex)
                {
                    errors.Add($"{c.FileName}：{ex.Message}");
                }
            }
        }, content: true);
        UpdateCounts();
        RefreshView();
        if (errors.Count > 0)
            Dialog.Show(this, "部分卡片刪除失敗：\n" + string.Join("\n", errors.Take(20)), title);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 復原 / 重做；文字框裡的 Ctrl+Z 留給文字本身
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool ctrlShift = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        if (Keyboard.FocusedElement is not TextBox && ((ctrl && e.Key is Key.Z or Key.Y) || (ctrlShift && e.Key == Key.Z)))
        {
            _ = ctrl && e.Key == Key.Z ? UndoAsync() : RedoAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            _ = LoadSectionAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            TreeSearchBox.Focus();
            TreeSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ToggleSelectedFavorite();
            e.Handled = true;
        }
        else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ToggleSelectedTest();
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None && CardList.IsKeyboardFocusWithin)
        {
            RenameSelectedFile();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && CardList.IsKeyboardFocusWithin)
        {
            DeleteSelected();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+滾輪一格調整縮圖大小的量（像素）。</summary>
    private const double ThumbWheelStep = 16;

    /// <summary>
    /// 滾輪一格平滑捲動固定距離，不受列高影響；按住 Shift 時改成左右捲動，
    /// 在清單上按住 Ctrl 時改成調整縮圖大小。
    /// </summary>
    private void Wheel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject d || d.FindDescendant<ScrollViewer>() is not { } sv) return;
        e.Handled = true;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (sender == CardList)
                ThumbSlider.Value = Math.Clamp(ThumbSize + Math.Sign(e.Delta) * ThumbWheelStep,
                    ThumbSlider.Minimum, ThumbSlider.Maximum);
            return;
        }

        // 清單和分類樹都用 ScrollUnit="Pixel"，捲動位置都是像素
        SmoothScroller.ScrollByWheel(sv, e.Delta);
    }

    private void SectionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionBox.SelectedItem is not SectionConfig s) return;
        _settings.CurrentSection = s.Key;
        _filter = null;
        _extraFilters.Clear();
        _backHistory.Clear();
        _forwardHistory.Clear();
        _filterRoots = [];
        _ = LoadSectionAsync(useCache: true);
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => _ = LoadSectionAsync();

    private void ThumbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ThumbSize = Math.Round(e.NewValue);
        _settings.ThumbnailSize = ThumbSize;
        if (_thumbColumn != null) _thumbColumn.Width = ThumbSize * CardAspect + 16;
    }

    private void GameRoot_Click(object sender, RoutedEventArgs e) => ChooseGameRoot();

    private void ChooseGameRoot()
    {
        var dlg = new OpenFolderDialog { Title = "選擇 Koikatsu 遊戲資料夾（裡面有 UserData）" };
        if (Directory.Exists(_settings.GameRoot)) dlg.InitialDirectory = _settings.GameRoot;
        if (dlg.ShowDialog(this) != true) return;
        if (!Directory.Exists(Path.Combine(dlg.FolderName, "UserData")))
        {
            Dialog.Show(this, "這個資料夾裡沒有 UserData，請選擇遊戲的根目錄。", Title);
            return;
        }
        _settings.GameRoot = dlg.FolderName;
        SaveSettings();
        StartGamePreview();
        _ = LoadSectionAsync();
    }

    private CategoryWindow? _categoryWindow;

    private async void Categories_Click(object sender, RoutedEventArgs e)
    {
        // 同時只開一個，避免兩個視窗互相蓋掉設定
        if (_categoryWindow != null)
        {
            _categoryWindow.Activate();
            return;
        }
        var dlg = _categoryWindow = new CategoryWindow(_settings, Section, _lib?.Root).Floating(this);
        await dlg.ShowAndWaitAsync();
        _categoryWindow = null;
        if (!dlg.Saved) return;
        await ReloadAfterCategoryChangeAsync();
    }

    /// <summary>左側樹的類別節點右鍵改名：資料夾跟著名稱的話一起改名，完成後重新讀取區塊。</summary>
    private async Task RenameCategoryAsync(CategoryConfig cat)
    {
        if (_lib is not { } lib) return;
        // 類別設定視窗開著時它手上的是舊設定，按確定會把改名蓋回去
        if (_categoryWindow != null)
        {
            Dialog.Show(this, "請先關閉類別設定視窗再改名", Title);
            _categoryWindow.Activate();
            return;
        }
        var oldName = cat.Name;
        var input = await Dialog.InputAsync(this, $"把類別「{oldName}」改名為：", Title, oldName);
        if (input == null || input.Trim() == oldName || _lib != lib || !lib.Categories.Contains(cat)) return;

        var oldFolder = cat.Folder;
        var oldDir = lib.CategoryDir(cat);
        string oldReal;
        try { oldReal = HardLink.GetFinalPath(oldDir); }
        catch (Exception) { oldReal = oldDir; }
        List<string> failed;
        try
        {
            failed = CategoryRename.Rename(lib.Section, lib.Root, cat, input);
        }
        catch (Exception ex)
        {
            Dialog.Show(this, "改名失敗：" + ex.Message, Title, MessageBoxImage.Warning);
            // 資料夾已經搬過去才失敗時，照實際的資料夾存檔並重新讀取，畫面才不會還指著舊路徑
            if (cat.Folder != oldFolder)
            {
                MoveHistoryPaths(oldFolder, cat, [oldDir, oldReal]);
                await ReloadAfterCategoryChangeAsync();
            }
            return;
        }
        var newName = cat.Name;
        // 資料夾搬了：歷史紀錄裡舊資料夾的路徑換成新的，復原以前的動作才不會作用在已經不存在的舊資料夾
        MoveHistoryPaths(oldFolder, cat, [oldDir, oldReal]);
        _treeRemap = k => CategoryRename.RemapKey(k, oldName, newName);
        if (_sortKey == "cat:" + oldName) _sortKey = "cat:" + newName;
        await ReloadAfterCategoryChangeAsync();
        if (failed.Count > 0)
            Dialog.Show(this, "改名完成，但以下最愛項目無法重建，請重新加入最愛：\n" + string.Join("\n", failed), Title);
    }

    private void MoveHistoryPaths(string oldFolder, CategoryConfig cat, string[] oldDirs)
    {
        if (_lib == null || cat.Folder == oldFolder) return;
        try
        {
            _history.MovePaths(oldDirs, _lib.CategoryDir(cat));
        }
        catch (Exception)
        {
            // 紀錄存不了只影響之後的復原，不影響改名本身
        }
    }

    /// <summary>類別設定改過後存檔並重新讀取區塊。</summary>
    private async Task ReloadAfterCategoryChangeAsync()
    {
        SaveSettings();
        // 類別改名、換資料夾時檔案不一定有變動，存著的結果照舊的設定讀的，不能再用
        _libCache.Clear();
        // 類別資料夾可能搬過了，不算程式外的變更
        if (_lib != null)
        {
            var root = _lib.Root;
            await _snapshotGate.WaitAsync();
            try { await Task.Run(() => LibrarySnapshot.Take(root).Save(SnapshotDir, root)); }
            catch (Exception) { }
            finally { _snapshotGate.Release(); }
        }
        await LoadSectionAsync();
    }

    /// <summary>
    /// 對話框開著時主視窗還能操作：回來時區塊可能換了、卡片可能刪掉了。
    /// 區塊換了傳回 false；卡片只留下還在的，全部不在了也傳回 false。
    /// </summary>
    private bool StillCurrent(Library lib, ref List<Card> cards)
    {
        if (_lib != lib) return false;
        var alive = lib.Cards.ToHashSet();
        cards = cards.Where(alive.Contains).ToList();
        return cards.Count > 0;
    }

    private bool CardStillExists(Library lib, Card card) => _lib == lib && lib.Cards.Contains(card);

    private bool ItemStillExists(Library lib, CategoryConfig cat, string item) =>
        _lib == lib && lib.Items.TryGetValue(cat.Name, out var items) && items.Contains(item, StringComparer.OrdinalIgnoreCase);

    #endregion
}
