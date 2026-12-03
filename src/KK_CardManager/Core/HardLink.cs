using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace KK_CardManager.Core;

public static partial class HardLink
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkNative(string newFile, string existingFile, IntPtr securityAttributes);

    /// <summary>在 <paramref name="linkPath"/> 建立指向 <paramref name="existingFile"/> 的硬連結。</summary>
    public static void Create(string linkPath, string existingFile)
    {
        if (!CreateHardLinkNative(linkPath, existingFile, IntPtr.Zero))
            throw new IOException($"無法建立硬連結：{linkPath}", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);
}
