using System.IO;
using System.Text.Json;

namespace KK_CardManager.Core;

public sealed class Settings
{
    /// <summary>作者資料夾的根目錄，卡片實體放在 AuthorRoot\作者\。</summary>
    public string AuthorRoot { get; set; } = "";

    /// <summary>作品資料夾的根目錄，硬連結放在 WorkRoot\作品\。</summary>
    public string WorkRoot { get; set; } = "";

    /// <summary>整理完成後刪除拖入的原檔。</summary>
    public bool DeleteSource { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KK_CardManager", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception)
        {
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }
}
