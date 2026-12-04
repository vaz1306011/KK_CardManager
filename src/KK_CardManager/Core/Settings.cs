using System.IO;
using System.Text.Json;

namespace KK_CardManager.Core;

/// <summary>tag 類別：對應到區塊底下的一個資料夾，每個子資料夾就是一個項目。</summary>
public sealed class CategoryConfig
{
    public string Name { get; set; } = "";

    /// <summary>相對於區塊根目錄的資料夾；空字串代表區塊根目錄本身。</summary>
    public string Folder { get; set; } = "";
}

/// <summary>一種卡片的存放區，例如女性角色卡（UserData\chara\female）。</summary>
public sealed class SectionConfig
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>相對於 UserData 的路徑。</summary>
    public string Path { get; set; } = "";

    public CardType CardType { get; set; }

    /// <summary>
    /// 測試資料夾（相對於區塊根目錄）：新匯入的卡會放一份在這裡，和 tag、最愛無關，
    /// 可以手動移入 / 移出；卡片沒有其他位置時也會留在這裡。
    /// </summary>
    public string InboxFolder { get; set; } = DefaultInboxFolder;

    public const string DefaultInboxFolder = "new";

    public List<CategoryConfig> Categories { get; set; } = [];

    /// <summary>
    /// 最愛資料夾（相對於區塊根目錄）：裡面的卡片硬連結是最愛卡片；
    /// 最愛項目是各類別資料夾底下同名資料夾裡指向項目資料夾的 junction。
    /// null 代表沒設定過，用預設值；空字串代表不使用。
    /// </summary>
    public string? FavoriteFolder { get; set; }

    /// <summary>上次離開時左側選取的節點，重開或切回這個區塊時還原。</summary>
    public string? LastFilter { get; set; }

    /// <summary>左側樹展開的節點；null 代表沒記錄過，預設展開各類別。</summary>
    public List<string>? ExpandedNodes { get; set; }

    /// <summary>清單排序的欄位與方向。</summary>
    public string SortKey { get; set; } = "imported";
    public bool SortDesc { get; set; } = true;

    /// <summary>清單欄位的排列順序（欄位 key）；沒記到的欄位接在後面。</summary>
    public List<string> ColumnOrder { get; set; } = [];

    /// <summary>隱藏的清單欄位（欄位 key）。</summary>
    public List<string> HiddenColumns { get; set; } = [];

    /// <summary>清單欄位寬度（欄位 key → 寬度）；沒記到的用預設寬度。</summary>
    public Dictionary<string, double> ColumnWidths { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveFavoriteFolder =>
        FavoriteFolder ?? (Key is "female" or "male" ? @"作者\#Fevorite" : "");
}

/// <summary>左側 tag 樹裡項目的排列方式。</summary>
public enum TreeSortMode
{
    /// <summary>依名稱</summary>
    Name,
    /// <summary>依卡片數量（多的在前，一樣多再依名稱）</summary>
    Count,
}

public enum NameMode
{
    /// <summary>遊戲內名稱(檔案名稱)</summary>
    Both,
    GameName,
    FileName,
}

/// <summary>主視窗還原狀態時的位置與大小，以及是否最大化。</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class Settings
{
    /// <summary>null 代表沒記錄過，用預設大小置中。</summary>
    public WindowPlacement? Window { get; set; }

    public NameMode NameMode { get; set; } = NameMode.Both;

    public TreeSortMode TreeSortMode { get; set; } = TreeSortMode.Name;

    /// <summary>右鍵的「尋找相同作者 / 作品…」合併成一個二級選單；false 則每個類別各一項放在第一層。</summary>
    public bool NestFindMenu { get; set; }

    /// <summary>遊戲預覽開關（第一次是開的）：開著時程式一打開就在背景啟動 CharaStudio，關著就不啟動。</summary>
    public bool GamePreviewEnabled { get; set; } = true;

    /// <summary>遊戲根目錄，底下有 UserData。</summary>
    public string GameRoot { get; set; } = "";

    public string CurrentSection { get; set; } = "female";

    public double ThumbnailSize { get; set; } = 96;

    public List<SectionConfig> Sections { get; set; } = DefaultSections();

    public SectionConfig Section(string key) =>
        Sections.FirstOrDefault(s => s.Key == key) ?? Sections[0];

    private static List<CategoryConfig> AuthorAndWork() =>
    [
        new() { Name = "作者", Folder = "作者" },
        new() { Name = "作品", Folder = "作品" },
    ];

    private static List<SectionConfig> DefaultSections() =>
    [
        new() { Key = "female", Name = "女性角色", Path = @"chara\female", CardType = CardType.Chara, Categories = AuthorAndWork() },
        new() { Key = "male", Name = "男性角色", Path = @"chara\male", CardType = CardType.Chara, Categories = AuthorAndWork() },
        new() { Key = "scene", Name = "場景", Path = @"studio\scene", CardType = CardType.Scene, Categories = [new() { Name = "作者", Folder = "" }] },
        new() { Key = "coordinate", Name = "服裝", Path = "coordinate", CardType = CardType.Coordinate },
    ];

    private static string FilePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KK_CardManager", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
                if (s is { Sections.Count: > 0 })
                {
                    s._lastSaved = JsonSerializer.Serialize(s, JsonOptions);
                    return s;
                }
            }
        }
        catch (Exception)
        {
        }
        return new Settings();
    }

    /// <summary>上次寫入檔案的內容，沒有變化就不重寫。</summary>
    private string? _lastSaved;

    /// <summary>有變化才寫入；先寫到暫存檔再取代，避免寫到一半當掉把設定檔弄壞。</summary>
    public void Save()
    {
        var json = JsonSerializer.Serialize(this, JsonOptions);
        if (json == _lastSaved) return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, FilePath, overwrite: true);
        _lastSaved = json;
    }
}
