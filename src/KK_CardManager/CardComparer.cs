using System.Collections;
using System.Runtime.InteropServices;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>清單排序：名稱用檔案總管的自然排序，tag 欄位空白的排最後。</summary>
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
            string ta = a[cat], tb = b[cat];
            // 空白一律排在最後，不受升降冪影響
            if (ta.Length == 0 || tb.Length == 0)
                return ta.Length == tb.Length ? StrCmpLogicalW(a.FileName, b.FileName) : ta.Length == 0 ? 1 : -1;
            r = StrCmpLogicalW(ta, tb);
        }
        else
        {
            r = key switch
            {
                "name" => StrCmpLogicalW(a.DisplayName, b.DisplayName),
                "fav" => a.IsFavorite.CompareTo(b.IsFavorite),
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
