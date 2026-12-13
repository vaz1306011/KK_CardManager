using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace KK_CardManager.Core;

/// <summary>
/// 用遊戲本身（CharaStudio + KK_CardManager.Renderer 外掛）畫服裝預覽；
/// 另外裝一個 BepInEx patcher（KK_CardManager.RenderPatcher），畫預覽時不載入用不到的外掛。
/// 外掛和這邊透過工作資料夾溝通（格式見外掛的 OutfitRenderer），畫好的圖依卡片內容的雜湊存起來，
/// 卡片改名、搬動、硬連結都能共用，卡片內容變了就要重畫。
/// </summary>
public static class OutfitRenders
{
    public const string PluginFileName = "KK_CardManager.Renderer.dll";
    public const string PatcherFileName = "KK_CardManager.RenderPatcher.dll";
    private const string ResourcePrefix = "KK_CardManager.Resources.";

    private static string BaseDir => AppPaths.LocalData;

    /// <summary>和外掛溝通的工作資料夾。</summary>
    public static string QueueDir => Path.Combine(BaseDir, "render-queue");

    private static string CacheDir => Path.Combine(BaseDir, "outfit-renders");

    public static string PluginPath(string gameRoot) => Path.Combine(gameRoot, "BepInEx", "plugins", PluginFileName);

    public static string PatcherPath(string gameRoot) => Path.Combine(gameRoot, "BepInEx", "patchers", PatcherFileName);

    /// <summary>預覽圖的畫法版本；外掛的畫法改變時加一，舊的預覽圖就會重畫。</summary>
    private const int RenderVersion = 2;

    /// <summary>卡片的預覽圖資料夾（依檔案內容雜湊和畫法版本）。</summary>
    public static string OutputDir(string cardPath)
    {
        using var fs = new FileStream(cardPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var hash = Convert.ToHexString(SHA256.HashData(fs))[..32];
        return Path.Combine(CacheDir, $"{hash}-{RenderVersion}");
    }

    /// <summary>刪掉不是目前畫法版本的預覽圖資料夾（畫法改變後就不會再用到）。</summary>
    public static void CleanupOldRenders()
    {
        if (!Directory.Exists(CacheDir)) return;
        foreach (var dir in Directory.GetDirectories(CacheDir))
        {
            if (Path.GetFileName(dir).EndsWith($"-{RenderVersion}", StringComparison.Ordinal)) continue;
            try { Directory.Delete(dir, true); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// 已經畫好的預覽圖（服裝編號 → 圖）；還沒畫完的服裝不在裡面。
    /// 重複讀同一張卡時傳 <paramref name="loaded"/>，沒改過的檔案直接用上次讀的圖。
    /// </summary>
    public static Dictionary<int, BitmapSource> LoadImages(string outDir, Dictionary<string, (DateTime Time, BitmapSource Image)>? loaded = null)
    {
        var result = new Dictionary<int, BitmapSource>();
        if (!Directory.Exists(outDir)) return result;
        foreach (var file in Directory.EnumerateFiles(outDir, "*.png"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int i)) continue;
            try
            {
                var time = File.GetLastWriteTimeUtc(file);
                if (loaded != null && loaded.TryGetValue(file, out var old) && old.Time == time)
                {
                    result[i] = old.Image;
                    continue;
                }
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(file);
                bmp.EndInit();
                bmp.Freeze();
                result[i] = bmp;
                if (loaded != null) loaded[file] = (time, bmp);
            }
            catch (Exception)
            {
                // 可能還在寫入，下次再讀
            }
        }
        return result;
    }

    /// <summary>
    /// 卡片重排服裝後，把原本畫好的圖照新順序複製到新卡片的資料夾，不用重畫。
    /// order[新位置] = 原本的服裝編號。
    /// </summary>
    public static void CopyReordered(string oldDir, string newDir, IReadOnlyList<int> order)
    {
        if (!IsDone(oldDir) || Error(oldDir) != null || IsDone(newDir)) return;
        try
        {
            Directory.CreateDirectory(newDir);
            for (int i = 0; i < order.Count; i++)
            {
                var src = Path.Combine(oldDir, $"{order[i]}.png");
                if (File.Exists(src)) File.Copy(src, Path.Combine(newDir, $"{i}.png"), true);
            }
            File.Copy(Path.Combine(oldDir, "done.txt"), Path.Combine(newDir, "done.txt"), true);
        }
        catch (Exception)
        {
            // 複製不了就之後再畫
        }
    }

    public static bool IsDone(string outDir) => File.Exists(Path.Combine(outDir, "done.txt"));

    public static string? Error(string outDir)
    {
        var file = Path.Combine(outDir, "error.txt");
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>外掛的狀態：null 表示沒在執行，否則是 loading / ready / busy。</summary>
    public static string? Status()
    {
        try
        {
            var lines = File.ReadAllLines(Path.Combine(QueueDir, "status.txt"));
            if (lines.Length < 2 || !long.TryParse(lines[1], out long ticks)) return null;
            // 外掛每兩秒更新一次；遊戲剛啟動、讀模組時可能卡住比較久
            var age = DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc);
            return age < TimeSpan.FromSeconds(lines[0] == "loading" ? 120 : 20) ? lines[0] : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>外掛和 patcher 是否都已裝好且是這個版本。</summary>
    public static bool IsPluginInstalled(string gameRoot) =>
        IsInstalled(PluginPath(gameRoot), PluginFileName) && IsInstalled(PatcherPath(gameRoot), PatcherFileName);

    /// <summary>把內嵌的外掛複製到遊戲的 BepInEx\plugins、patcher 複製到 BepInEx\patchers。</summary>
    public static void InstallPlugin(string gameRoot)
    {
        var plugins = Path.Combine(gameRoot, "BepInEx", "plugins");
        if (!Directory.Exists(plugins)) throw new DirectoryNotFoundException($"找不到 BepInEx 外掛資料夾：{plugins}");
        Install(PluginPath(gameRoot), PluginFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(PatcherPath(gameRoot))!);
        Install(PatcherPath(gameRoot), PatcherFileName);
    }

    private static bool IsInstalled(string path, string fileName) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(Embedded(fileName));

    /// <summary>
    /// 安裝一個內嵌的 dll，已經是這個版本就不動。遊戲開著時舊的 dll 被載入、不能覆寫，
    /// 先把它改名（.old，BepInEx 不會載入）再放新的，下次開遊戲就是新版；改名的舊檔之後再刪。
    /// </summary>
    private static void Install(string path, string fileName)
    {
        foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path)!, fileName + ".*.old"))
        {
            try { File.Delete(old); }
            catch (Exception) { }
        }
        if (IsInstalled(path, fileName)) return;
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, Embedded(fileName));
        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                File.Move(path, $"{path}.{Guid.NewGuid():N}.old");
            }
            catch (UnauthorizedAccessException)
            {
                File.Move(path, $"{path}.{Guid.NewGuid():N}.old");
            }
        }
        File.Move(temp, path);
    }

    private static byte[] Embedded(string fileName)
    {
        using var s = typeof(OutfitRenders).Assembly.GetManifestResourceStream(ResourcePrefix + fileName)
                      ?? throw new InvalidOperationException("找不到內嵌的預覽外掛：" + fileName);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static Timer? _heartbeat;

    /// <summary>
    /// 告訴背景的 CharaStudio「KK_CardManager 還在」：定期更新 heartbeat 檔，直到程式結束。
    /// 外掛閒置時不會自己關閉，只有收到 quit 或 heartbeat 太久沒更新（程式意外結束）才關閉。
    /// </summary>
    public static void KeepAlive()
    {
        TouchHeartbeat();
        _heartbeat ??= new Timer(_ => TouchHeartbeat(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    private static void TouchHeartbeat()
    {
        try
        {
            Directory.CreateDirectory(QueueDir);
            File.WriteAllText(Path.Combine(QueueDir, "heartbeat"), DateTime.UtcNow.Ticks.ToString());
        }
        catch (Exception)
        {
            // 下次再寫
        }
    }

    /// <summary>背景的 CharaStudio 沒在執行就啟動；剛要它關閉、它還沒看到的話取消，繼續用同一個。</summary>
    public static void EnsureStudio(string gameRoot)
    {
        Directory.CreateDirectory(QueueDir);
        File.Delete(Path.Combine(QueueDir, "quit"));
        if (Status() == null) StartStudio(gameRoot);
        else KeepAlive();
    }

    /// <summary>馬上結束背景的 CharaStudio（要換遊戲路徑或外掛版本重開，不能等它自己關）。</summary>
    internal static void Kill()
    {
        KillLeftover();
        try
        {
            File.Delete(Path.Combine(QueueDir, "status.txt"));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>啟動 CharaStudio，讓外掛開始等工作。</summary>
    public static void StartStudio(string gameRoot)
    {
        var exe = Path.Combine(gameRoot, "CharaStudio.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException($"找不到 CharaStudio：{exe}");
        Directory.CreateDirectory(QueueDir);
        File.Delete(Path.Combine(QueueDir, "quit"));
        // 上次留下的工作（已經關掉的視窗）不用畫；開著的視窗會再排
        ClearQueue();
        KeepAlive();
        // 先寫一份 loading 狀態，避免啟動期間被當成沒在執行而重複啟動
        File.WriteAllText(Path.Combine(QueueDir, "status.txt"), "loading\n" + DateTime.UtcNow.Ticks);
        // 在另一個看不到的桌面上執行，遊戲視窗從頭到尾都不會出現在使用者的桌面和工作列
        _desktop = _desktop != IntPtr.Zero ? _desktop : CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (_desktop == IntPtr.Zero) throw new InvalidOperationException("無法建立背景桌面：" + Marshal.GetLastPInvokeErrorMessage());
        var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = @"WinSta0\" + DesktopName };
        var cmd = new StringBuilder($"\"{exe}\" --kkcm-render \"{QueueDir}\"");
        KillLeftover();
        if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, gameRoot, ref si, out var pi))
            throw new InvalidOperationException("無法啟動 CharaStudio：" + Marshal.GetLastPInvokeErrorMessage());
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        try { File.WriteAllText(PidFile, pi.dwProcessId.ToString()); }
        catch (Exception) { }
    }

    private static string PidFile => Path.Combine(QueueDir, "studio.pid");

    /// <summary>
    /// 上次啟動、已經不再回應（沒有狀態）卻還沒結束的背景 CharaStudio：在看不到的桌面上沒人能關，先結束它。
    /// 只處理自己記下的程序編號，而且要是 CharaStudio。
    /// </summary>
    private static void KillLeftover()
    {
        try
        {
            if (!File.Exists(PidFile) || !int.TryParse(File.ReadAllText(PidFile), out int pid)) return;
            using var p = Process.GetProcessById(pid);
            if (p.ProcessName.Equals("CharaStudio", StringComparison.OrdinalIgnoreCase)) p.Kill();
        }
        catch (Exception)
        {
            // 已經結束了
        }
    }

    private const string DesktopName = "KK_CardManager_Render";
    private const uint GenericAll = 0x10000000;

    /// <summary>背景桌面；程式結束前一直留著（裡面沒有程式時不佔資源）。</summary>
    private static IntPtr _desktop;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devMode, uint flags, uint access, IntPtr attributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInfo);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>外掛正在畫的卡的輸出資料夾（外掛寫在 current.txt）；沒在畫時為 null。</summary>
    public static string? Current()
    {
        try
        {
            var file = Path.Combine(QueueDir, "current.txt");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string JobFile(string outDir) => Path.Combine(QueueDir,
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(outDir).ToUpperInvariant())))[..16] + ".job");

    /// <summary>
    /// 請外掛畫這張卡。每張卡一個工作，外掛先畫最近排的（使用者正在看的視窗），
    /// 正在畫別張卡時會停下來先畫這張，之後再回去畫完。已經畫好的服裝留著，接著畫剩下的；
    /// <paramref name="force"/> 為 true 時全部重畫。
    /// </summary>
    public static void Enqueue(string cardPath, string outDir, bool force = false)
    {
        Directory.CreateDirectory(QueueDir);
        if (Directory.Exists(outDir))
        {
            foreach (var f in Directory.GetFiles(outDir))
            {
                var name = Path.GetFileName(f);
                if (force || name.Equals("done.txt", StringComparison.OrdinalIgnoreCase) || name.Equals("error.txt", StringComparison.OrdinalIgnoreCase))
                    File.Delete(f);
            }
        }
        var temp = Path.Combine(QueueDir, Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(temp, $"{cardPath}\t{outDir}{(force ? "\tforce" : "")}\n");
        // 取代同一張卡原本的工作，修改時間變成最新，外掛就會先畫它
        File.Move(temp, JobFile(outDir), true);
        File.SetLastWriteTimeUtc(JobFile(outDir), DateTime.UtcNow);
    }

    /// <summary>不用再畫這張卡了（視窗關掉）；外掛正在畫的話會停下來，已經畫好的服裝圖留著。</summary>
    public static void Cancel(string outDir)
    {
        try
        {
            File.Delete(JobFile(outDir));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>清掉所有工作和「正在畫」的記號（重新啟動遊戲前，上次留下的不再需要）。</summary>
    internal static void ClearQueue()
    {
        if (!Directory.Exists(QueueDir)) return;
        foreach (var f in Directory.GetFiles(QueueDir, "*.job").Append(Path.Combine(QueueDir, "current.txt")))
        {
            try
            {
                File.Delete(f);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>請外掛關閉遊戲。</summary>
    public static void Quit()
    {
        try
        {
            if (Status() != null) File.WriteAllText(Path.Combine(QueueDir, "quit"), "");
        }
        catch (Exception)
        {
        }
    }
}
