using System.IO;

namespace KK_CardManager.Core;

public sealed record OrganizeResult(string AuthorPath, string? WorkPath, bool AlreadyExisted);

/// <summary>
/// 把卡片放進 AuthorRoot\作者\，再在 WorkRoot\作品\ 建一個硬連結。
/// </summary>
public sealed class CardOrganizer(Settings settings)
{
    public static IEnumerable<string> ListFolders(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>()
                .Order(StringComparer.CurrentCultureIgnoreCase)
            : [];

    public OrganizeResult Organize(string source, string author, string? work)
    {
        if (string.IsNullOrWhiteSpace(settings.AuthorRoot) || !Directory.Exists(settings.AuthorRoot))
            throw new InvalidOperationException("尚未設定作者資料夾，或資料夾不存在");
        author = CheckFolderName(author, "作者");

        if (!string.IsNullOrWhiteSpace(work))
        {
            work = CheckFolderName(work, "作品");
            if (string.IsNullOrWhiteSpace(settings.WorkRoot) || !Directory.Exists(settings.WorkRoot))
                throw new InvalidOperationException("尚未設定作品資料夾，或資料夾不存在");
            if (!HardLink.SameVolume(settings.AuthorRoot, settings.WorkRoot))
                throw new InvalidOperationException("作者資料夾和作品資料夾必須在同一個磁碟上才能建立硬連結");
        }
        else
        {
            work = null;
        }

        var fileName = Path.GetFileName(source);
        var authorDir = Directory.CreateDirectory(Path.Combine(settings.AuthorRoot, author)).FullName;
        var (authorPath, existed) = PlaceFile(source, authorDir, fileName, path => File.Copy(source, path));

        string? workPath = null;
        if (work != null)
        {
            var workDir = Directory.CreateDirectory(Path.Combine(settings.WorkRoot, work)).FullName;
            (workPath, _) = PlaceFile(authorPath, workDir, Path.GetFileName(authorPath),
                path => HardLink.Create(path, authorPath));
        }

        if (settings.DeleteSource && !PathEquals(source, authorPath))
            File.Delete(source);

        return new OrganizeResult(authorPath, workPath, existed);
    }

    /// <summary>
    /// 在目錄裡放一份檔案。同名且內容相同就沿用；同名但內容不同就改名成「名稱 (2).png」。
    /// </summary>
    private static (string Path, bool Existed) PlaceFile(string source, string dir, string fileName, Action<string> create)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 1; ; i++)
        {
            var target = Path.Combine(dir, i == 1 ? fileName : $"{name} ({i}){ext}");
            if (!File.Exists(target))
            {
                create(target);
                return (target, false);
            }
            if (PathEquals(source, target) || SameContent(source, target))
                return (target, true);
        }
    }

    private static string CheckFolderName(string name, string label)
    {
        name = name.Trim();
        if (name.Length == 0)
            throw new InvalidOperationException($"請選擇{label}");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new InvalidOperationException($"{label}名稱含有不能當資料夾名稱的字元：{name}");
        return name;
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameContent(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        using var sa = fa.OpenRead();
        using var sb = fb.OpenRead();
        var ba = new byte[81920];
        var bb = new byte[81920];
        while (true)
        {
            int na = sa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false);
            int nb = sb.ReadAtLeast(bb, bb.Length, throwOnEndOfStream: false);
            if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb))) return false;
            if (na == 0) return true;
        }
    }
}
