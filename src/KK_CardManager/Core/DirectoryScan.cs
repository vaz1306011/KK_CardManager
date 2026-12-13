using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KK_CardManager.Core;

/// <summary>
/// 資料夾清單裡的一個 png。大小和時間是清單裡記的，同一張卡有多個硬連結時，
/// 只有改動時用到的那個位置會更新，其他位置可能是舊的。<paramref name="Index"/> 一定是對的。
/// </summary>
/// <param name="Change">中繼資料最後變更時間：內容、屬性、替代資料流改了都會變，改回修改時間也瞞不過。</param>
public readonly record struct DirectoryEntry(string Path, ulong Index, long Size, long Write, long Change);

/// <summary>
/// 不打開任何檔案，只讀資料夾的內容就列出底下所有 png 和它們的檔案識別碼、大小、時間，幾千張也只要幾十毫秒。
/// </summary>
public static partial class DirectoryScan
{
    private const int FileIdBothDirectoryInfo = 10, FileIdBothDirectoryRestartInfo = 11;
    private const int ErrorFileNotFound = 2, ErrorPathNotFound = 3, ErrorAccessDenied = 5, ErrorNoMoreFiles = 18;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, byte* buffer, uint size);

    /// <summary>
    /// <paramref name="root"/> 底下（包含子資料夾）的所有 png；和 <see cref="Directory.EnumerateFiles(string, string)"/>
    /// 一樣由上往下一層一層列。不跟進 junction / symlink，略過隱藏、系統和沒有權限的。
    /// </summary>
    public static unsafe List<DirectoryEntry> Png(string root)
    {
        var result = new List<DirectoryEntry>();
        var pending = new Queue<string>();
        pending.Enqueue(root);
        var buffer = new byte[64 * 1024];
        while (pending.TryDequeue(out var dir))
        {
            using var handle = Open(dir);
            if (handle.IsInvalid)
            {
                if (Skip(dir == root, Marshal.GetLastWin32Error())) continue;
                throw Error(dir);
            }
            var infoClass = FileIdBothDirectoryRestartInfo;
            fixed (byte* p = buffer)
            {
                while (GetFileInformationByHandleEx(handle, infoClass, p, (uint)buffer.Length))
                {
                    infoClass = FileIdBothDirectoryInfo;
                    for (int offset = 0, next = -1; next != 0; offset += next)
                    {
                        // FILE_ID_BOTH_DIR_INFO
                        var e = buffer.AsSpan(offset);
                        next = BinaryPrimitives.ReadInt32LittleEndian(e);
                        var attributes = (FileAttributes)BinaryPrimitives.ReadInt32LittleEndian(e[56..]);
                        var name = new string(MemoryMarshal.Cast<byte, char>(
                            e.Slice(104, BinaryPrimitives.ReadInt32LittleEndian(e[60..]))));
                        if ((attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0
                            || name is "." or "..")
                            continue;
                        if ((attributes & FileAttributes.Directory) != 0)
                            pending.Enqueue(Path.Join(dir, name));
                        else if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            result.Add(new DirectoryEntry(Path.Join(dir, name),
                                BinaryPrimitives.ReadUInt64LittleEndian(e[96..]),
                                BinaryPrimitives.ReadInt64LittleEndian(e[40..]),
                                BinaryPrimitives.ReadInt64LittleEndian(e[24..]),
                                BinaryPrimitives.ReadInt64LittleEndian(e[32..])));
                    }
                }
            }
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNoMoreFiles && !Skip(dir == root, error)) throw Error(dir);
        }
        return result;
    }

    private static SafeFileHandle Open(string dir)
    {
        const uint listDirectory = 1, shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        var full = Path.GetFullPath(dir);
        // 直接呼叫 Windows API 要自己加前置字串，太長的路徑才開得起來
        if (full.Length >= 248 && !full.StartsWith(@"\\?\"))
            full = full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
        return CreateFile(full, listDirectory, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
    }

    /// <summary>子資料夾沒有權限、或列到一半被刪掉時略過。</summary>
    private static bool Skip(bool isRoot, int error) =>
        !isRoot && error is ErrorAccessDenied or ErrorFileNotFound or ErrorPathNotFound;

    private static IOException Error(string dir) =>
        new($"無法讀取資料夾：{dir}", new Win32Exception(Marshal.GetLastWin32Error()));
}
