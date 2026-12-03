using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KK_CardManager.Core;

/// <summary>同一個實體檔案的識別碼：磁碟序號 + 檔案索引，所有硬連結都相同。</summary>
public readonly record struct FileKey(uint Volume, ulong Index);

public static partial class HardLink
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkNative(string newFile, string existingFile, IntPtr securityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);

    /// <summary>在 <paramref name="linkPath"/> 建立指向 <paramref name="existingFile"/> 的硬連結。</summary>
    public static void Create(string linkPath, string existingFile)
    {
        if (!CreateHardLinkNative(linkPath, existingFile, IntPtr.Zero))
            throw new IOException($"無法建立硬連結：{linkPath}", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    public static FileKey GetKey(string path)
    {
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(h, out var info))
            throw new IOException($"無法讀取檔案資訊：{path}", new Win32Exception(Marshal.GetLastWin32Error()));
        return new FileKey(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }
}
