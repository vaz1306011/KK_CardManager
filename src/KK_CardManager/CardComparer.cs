using System.Collections;
using System.Runtime.InteropServices;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>清單排序：名稱用檔案總管的自然排序，tag 欄位空白的當作最小（升冪在最前面、降冪在最後面）。</summary>
public sealed partial class CardComparer(string key, bool descending) : IComparer
{
    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string a, string b);

    public int Compare(object? x, object? y)
    {
        if (x is not Card a || y is not Card b) return 0;
        int r;
        if (key.StartsWith("cat:"))
        {
            var cat = key[4..];
            // 空字串本來就比任何字串小，空白的會排在升冪最前面
            r = StrCmpLogicalW(a[cat], b[cat]);
        }
        else
        {
            r = key switch
            {
                "name" => StrCmpLogicalW(a.DisplayName, b.DisplayName),
                "fav" => a.IsFavorite.CompareTo(b.IsFavorite),
                "game" => a.IsSunshine.CompareTo(b.IsSunshine),
                "mods" => (a.MissingMods?.Count ?? -1).CompareTo(b.MissingMods?.Count ?? -1),
                "scenetime" => (a.SceneSeconds ?? -1).CompareTo(b.SceneSeconds ?? -1),
                "size" => a.Size.CompareTo(b.Size),
                "modified" => a.Modified.CompareTo(b.Modified),
                "imported" => a.Imported.CompareTo(b.Imported),
                _ => 0,
            };
        }
        if (r == 0) r = StrCmpLogicalW(a.FileName, b.FileName);
        return descending ? -r : r;
    }
}
