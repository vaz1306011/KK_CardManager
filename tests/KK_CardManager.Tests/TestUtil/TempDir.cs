using System.IO;

namespace KK_CardManager.Tests.TestUtil;

/// <summary>測試用的暫存資料夾（在系統暫存目錄，NTFS 才能用硬連結和替代資料流），結束時刪除。</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "KK_CardManager.Tests", Guid.NewGuid().ToString("N")[..8]);

    public TempDir() => Directory.CreateDirectory(Path);

    public string this[string relative] => System.IO.Path.Combine(Path, relative);

    /// <summary>寫入檔案（自動建立資料夾），傳回完整路徑。</summary>
    public string Write(string relative, byte[] bytes)
    {
        var p = this[relative];
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    public void Dispose()
    {
        try
        {
            // 先拿掉唯讀，junction 只刪連結本身
            foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Path, true);
        }
        catch (Exception)
        {
            // 清不掉就留在暫存目錄
        }
    }
}
