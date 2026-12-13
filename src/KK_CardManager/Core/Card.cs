using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;

namespace KK_CardManager.Core;

public sealed class Card : INotifyPropertyChanged
{
    private static readonly SemaphoreSlim ThumbLimiter = new(4);

    public FileKey Key { get; }

    /// <summary>這張卡的所有硬連結位置。</summary>
    public List<string> Paths { get; } = [];

    public string FileName { get; private set; }
    public long Size { get; private set; }
    public string SizeText => FileUtil.FormatSize(Size);
    public DateTime Modified { get; private set; }

    /// <summary>匯入時間：檔案建立時間（所有硬連結共用）。</summary>
    public DateTime Imported { get; }

    /// <summary>遊戲內讀到的名稱（角色卡的角色名）。角色名留空時為空字串；沒有角色名的卡（例如場景卡）為 null。</summary>
    public string? GameName
    {
        get => _gameName;
        internal set
        {
            _gameName = value;
            OnPropertyChanged(nameof(GameName));
            OnPropertyChanged(nameof(DisplayName));
        }
    }

    private string? _gameName;

    private bool _isSunshine;

    /// <summary>Koikatsu Sunshine 的角色卡，KK 遊戲讀不進來，要先轉成 KK 卡。</summary>
    public bool IsSunshine
    {
        get => _isSunshine;
        internal set
        {
            _isSunshine = value;
            OnPropertyChanged(nameof(IsSunshine));
            OnPropertyChanged(nameof(GameText));
        }
    }

    /// <summary>類型欄：角色卡顯示 KK 或 KKS。</summary>
    public string GameText => IsSunshine ? "KKS" : "KK";

    /// <summary>場景卡的動畫長度（秒）；還沒讀或沒有 Timeline 資料時為 null。</summary>
    public double? SceneSeconds { get; private set; }

    /// <summary>場景時間是否讀過了。</summary>
    public bool SceneTimeRead { get; private set; }

    public string SceneTimeText => SceneSeconds is { } s ? SceneTime.Format(s) : "";

    internal void SetSceneTime(double? seconds)
    {
        SceneSeconds = seconds;
        SceneTimeRead = true;
        OnPropertyChanged(nameof(SceneSeconds));
        OnPropertyChanged(nameof(SceneTimeText));
    }

    private IReadOnlyList<string>? _missingMods;

    /// <summary>卡片用到、但遊戲 mods 資料夾裡沒有的模組 GUID；還沒檢查時為 null。</summary>
    public IReadOnlyList<string>? MissingMods
    {
        get => _missingMods;
        internal set
        {
            _missingMods = value;
            OnPropertyChanged(nameof(MissingMods));
            OnPropertyChanged(nameof(ModStatusText));
            OnPropertyChanged(nameof(MissingModsTip));
            OnPropertyChanged(nameof(HasMissingMods));
        }
    }

    public bool HasMissingMods => _missingMods is { Count: > 0 };

    /// <summary>模組欄：還沒檢查時空白。</summary>
    public string ModStatusText => _missingMods == null ? "" : _missingMods.Count == 0 ? "完整" : $"缺少 {_missingMods.Count} 個";

    public string? MissingModsTip => HasMissingMods ? "缺少的模組：\n" + string.Join("\n", _missingMods!) : null;

    /// <summary>名稱欄的顯示方式，所有卡片共用。</summary>
    public static NameMode NameMode { get; set; } = NameMode.Both;

    /// <summary>
    /// 依 <see cref="NameMode"/> 組合的名稱。角色名留空時和遊戲裡一樣顯示空白，例如「(檔名.png)」；
    /// 沒有角色名的卡（例如場景卡）一律顯示檔名。
    /// </summary>
    public string DisplayName => GameName == null ? FileName : NameMode switch
    {
        NameMode.GameName => GameName,
        NameMode.FileName => FileName,
        _ => $"{GameName}({FileName})",
    };

    /// <summary>視窗標題用的名稱「角色名(檔名)」，不受 <see cref="NameMode"/> 影響；沒有角色名的卡只顯示檔名。</summary>
    public string TitleName => GameName == null ? FileName : $"{GameName}({FileName})";

    /// <summary>修改 / 查看卡片的視窗標題：「動作 - 角色名(檔名)」，多張時加上「等 N 張」。</summary>
    public static string WindowTitle(string action, IReadOnlyList<Card> cards) =>
        cards.Count switch
        {
            0 => action,
            1 => $"{action} - {cards[0].TitleName}",
            _ => $"{action} - {cards[0].TitleName} 等 {cards.Count} 張",
        };

    /// <summary>切換 <see cref="NameMode"/> 後通知畫面更新。</summary>
    public void NotifyDisplayName() => OnPropertyChanged(nameof(DisplayName));

    private string? _url;

    /// <summary>對應的網站（例如 pixiv 作品頁），沒有時為 null。</summary>
    public string? Url
    {
        get => _url;
        internal set
        {
            _url = value;
            OnPropertyChanged(nameof(Url));
        }
    }

    private Dictionary<string, List<string>> _tags = [];

    public Card(FileKey key, string path)
        : this(key, path, new FileInfo(path))
    {
    }

    private Card(FileKey key, string path, FileInfo fi)
        : this(key, path, fi.Length, fi.LastWriteTimeUtc, fi.CreationTimeUtc)
    {
    }

    /// <summary>大小和時間已經知道時用，不用讀檔案。</summary>
    public Card(FileKey key, string path, long size, DateTime writeUtc, DateTime createUtc)
    {
        Key = key;
        FileName = Path.GetFileName(path);
        Size = size;
        Modified = writeUtc.ToLocalTime();
        Imported = createUtc.ToLocalTime();
    }

    /// <summary>檔案改名後更新檔名。</summary>
    internal void SetFileName(string name)
    {
        FileName = name;
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(DisplayName));
    }

    /// <summary>檔案內容被改寫後重新讀取大小與修改時間。</summary>
    internal void RefreshFileInfo()
    {
        var fi = new FileInfo(Paths[0]);
        Size = fi.Length;
        Modified = fi.LastWriteTime;
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(Modified));
    }

    public IReadOnlyList<string> TagsOf(string category) =>
        _tags.TryGetValue(category, out var l) ? l : [];

    public bool HasAnyTag => _tags.Values.Any(l => l.Count > 0);

    /// <summary>給清單欄位綁定用：Path="[作者]"。</summary>
    public string this[string category] =>
        string.Join("、", TagsOf(category).Select(t => t.Replace('\\', '/')));

    /// <summary>單張卡片的最愛（在最愛資料夾裡有硬連結）。</summary>
    public bool IsFavorite { get; private set; }

    public string FavoriteText => IsFavorite ? "★" : "☆";

    /// <summary>在測試資料夾（預設 new）裡有一份。</summary>
    public bool InTest { get; private set; }

    internal void SetTags(Dictionary<string, List<string>> tags, bool favorite, bool inTest)
    {
        _tags = tags;
        IsFavorite = favorite;
        InTest = inTest;
        OnPropertyChanged("Item[]");
        OnPropertyChanged(nameof(HasAnyTag));
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteText));
    }

    private BitmapImage? _thumbnail;
    private bool _thumbRequested;

    /// <summary>第一次被畫面用到時才在背景讀縮圖。</summary>
    public BitmapImage? Thumbnail
    {
        get
        {
            if (!_thumbRequested)
            {
                _thumbRequested = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
    }

    private async Task LoadThumbnailAsync()
    {
        var path = Paths.FirstOrDefault();
        if (path == null) return;
        await ThumbLimiter.WaitAsync();
        try
        {
            _thumbnail = await Task.Run(() =>
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                catch (Exception)
                {
                    return null;
                }
            });
        }
        finally
        {
            ThumbLimiter.Release();
        }
        OnPropertyChanged(nameof(Thumbnail));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
