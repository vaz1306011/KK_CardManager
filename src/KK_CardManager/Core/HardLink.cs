using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Text;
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
        // 三個 FILETIME 各拆成兩個 uint：宣告成 long 會對齊到 8 個位元組，後面的欄位全部錯開
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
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

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle handle, char* buffer, uint length, uint flags);

    /// <summary>解析所有 junction / 符號連結後的真實路徑（檔案或資料夾皆可）。</summary>
    public static unsafe string GetFinalPath(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        using var h = CreateFile(path, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (h.IsInvalid)
            throw new IOException($"無法開啟：{path}", new Win32Exception(Marshal.GetLastWin32Error()));

        var buf = new char[1024];
        uint len;
        fixed (char* p = buf) len = GetFinalPathNameByHandle(h, p, (uint)buf.Length, 0);
        if (len == 0 || len >= buf.Length)
            throw new IOException($"無法解析路徑：{path}", new Win32Exception(Marshal.GetLastWin32Error()));

        var s = new string(buf, 0, (int)len);
        if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s[8..];
        if (s.StartsWith(@"\\?\")) return s[4..];
        return s;
    }

    /// <summary>在 <paramref name="linkPath"/> 建立指向 <paramref name="existingFile"/> 的硬連結。</summary>
    public static void Create(string linkPath, string existingFile)
    {
        if (!CreateHardLinkNative(linkPath, existingFile, IntPtr.Zero))
            throw new IOException($"無法建立硬連結：{linkPath}", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte* inBuffer, uint inSize,
        IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);

    /// <summary>
    /// 在 <paramref name="link"/> 建立指向 <paramref name="target"/> 資料夾的 junction。
    /// 直接寫入 reparse point，不經過 cmd mklink，路徑裡有 &amp;、% 等字元也不會出錯。
    /// </summary>
    public static unsafe void CreateJunction(string link, string target)
    {
        const uint genericWrite = 0x40000000, openExisting = 3;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        const uint ioReparseTagMountPoint = 0xA0000003, fsctlSetReparsePoint = 0x000900A4;

        target = Path.GetFullPath(target);
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);

        // REPARSE_DATA_BUFFER（MountPointReparseBuffer）：兩個名稱各自以 \0 結尾
        int pathBytes = substitute.Length + 2 + print.Length + 2;
        var buf = new byte[8 + 8 + pathBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), ioReparseTagMountPoint);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)(8 + pathBytes)); // ReparseDataLength
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), 0);                        // SubstituteNameOffset
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), (ushort)substitute.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12), (ushort)(substitute.Length + 2)); // PrintNameOffset
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14), (ushort)print.Length);
        substitute.CopyTo(buf, 16);
        print.CopyTo(buf, 16 + substitute.Length + 2);

        Directory.CreateDirectory(link);
        try
        {
            using var h = CreateFile(link, genericWrite, 0, IntPtr.Zero, openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
            if (h.IsInvalid)
                throw new IOException($"無法開啟：{link}", new Win32Exception(Marshal.GetLastWin32Error()));
            fixed (byte* p = buf)
            {
                if (!DeviceIoControl(h, fsctlSetReparsePoint, p, (uint)buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    throw new IOException($"無法建立 junction：{link}", new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        catch
        {
            try { Directory.Delete(link); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>
    /// 資料夾清單裡的 64 位元檔案識別碼換成和 <see cref="GetKey"/> 一樣的值。
    /// 清單不含磁碟序號，用 <see cref="GetVolume"/> 另外拿。
    /// </summary>
    internal static FileKey KeyOfFileId(uint volume, ulong fileId) => new(volume, fileId);

    /// <summary>資料夾所在磁碟的序號；資料夾是 junction 時是它指到的那個磁碟。</summary>
    internal static uint GetVolume(string dir)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        using var h = CreateFile(dir, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (h.IsInvalid)
            throw new IOException($"無法開啟：{dir}", new Win32Exception(Marshal.GetLastWin32Error()));
        return Information(h, dir).VolumeSerialNumber;
    }

    public static FileKey GetKey(string path)
    {
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var info = Information(h, path);
        return new FileKey(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }

    private static ByHandleFileInformation Information(SafeFileHandle h, string path)
    {
        if (!GetFileInformationByHandle(h, out var info))
            throw new IOException($"無法讀取檔案資訊：{path}", new Win32Exception(Marshal.GetLastWin32Error()));
        return info;
    }
}
