using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using KKAPI.Studio;
using Studio;
using UnityEngine;
using UnityRenderer = UnityEngine.Renderer;

namespace KK_CardManager.Renderer;

/// <summary>
/// 替 KK_CardManager 畫角色卡每套服裝的預覽圖。
/// 只有用 --kkcm-render 工作資料夾 啟動 CharaStudio 時才會動作，平常開遊戲完全不做事。
///
/// 和 KK_CardManager 之間用工作資料夾溝通：
/// - status.txt：外掛寫入，第一行 loading / ready，第二行是最後更新時間（UTC ticks），每兩秒更新一次。
/// - *.job：KK_CardManager 寫入，每張卡一個，內容是「卡片路徑 Tab 輸出資料夾」，最後加上「Tab force」表示全部重畫。
///   外掛先畫修改時間最新的（使用者正在看的），畫完才刪掉。畫的途中出現更新的工作（使用者切到別的視窗）、
///   這張卡的工作被刪掉（視窗關掉）或要求重畫時就停下來，已經畫好的服裝圖留著，之後回來接著畫剩下的。
///   每張卡在輸出資料夾寫入 0.png、1.png…（每套服裝一張），全部完成後寫 done.txt，失敗則寫 error.txt。
/// - current.txt：外掛寫入，正在畫的卡的輸出資料夾。
/// - heartbeat：KK_CardManager 執行期間定期更新；太久沒更新（KK_CardManager 意外結束）時外掛關閉遊戲。
/// - quit：KK_CardManager 建立這個檔案時外掛關閉遊戲。
/// </summary>
[BepInPlugin(Guid, "KK_CardManager Outfit Renderer", Version)]
[BepInDependency(KKAPI.KoikatuAPI.GUID)]
[BepInProcess("CharaStudio")]
public sealed class OutfitRenderer : BaseUnityPlugin
{
    public const string Guid = "kk_cardmanager.renderer";
    public const string Version = "1.7.1";

    private const string ArgName = "--kkcm-render";
    /// <summary>畫的大小（正方形，T-pose 張開手臂時寬高差不多）；畫完會裁掉周圍的空白。</summary>
    private const int Size = 1600;

    /// <summary>多重取樣反鋸齒的倍數。</summary>
    private const int AntiAliasing = 8;

    /// <summary>
    /// KK_CardManager 多久沒更新 heartbeat 就關閉遊戲（它意外結束、沒送 quit 時的保險）。
    /// 閒置不會關閉：預覽開著時要一直待命，直到使用者關掉預覽或 KK_CardManager。
    /// </summary>
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromMinutes(2);

    /// <summary>等工作時和畫圖時的畫格率上限；等工作時每 0.1 秒檢查一次，至少要每秒 10 格。</summary>
    private const int IdleFrameRate = 10;
    private const int BusyFrameRate = 120;

    /// <summary>換好服裝後等頭髮、裙子晃完的遊戲時間（秒）。</summary>
    private const float SettleTime = 0.8f;

    /// <summary>
    /// 等晃完時遊戲時間走快的倍數：物理模擬跑的量一樣，實際只要三分之一的時間。
    /// DynamicBone 每個畫格最多模擬 3 步，畫格率夠高時不會漏掉。
    /// </summary>
    private const float SettleSpeed = 3f;

    private readonly DateTime _started = DateTime.UtcNow;

    private string _dir;
    private DateTime _lastStatus = DateTime.MinValue;
    private string _state = "loading";
    private bool _settling;
    private bool _cleanupHooked;

    private void Awake()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, ArgName);
        if (i < 0 || i + 1 >= args.Length) return;
        _dir = args[i + 1];
        if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
        TryDelete(Path.Combine(_dir, "current.txt"));
        // 在看不到的背景桌面上執行，沒有焦點也要繼續跑
        Application.runInBackground = true;
        SkipCleanup.Active = true;
        WriteStatus(true);
        StartCoroutine(Run());
    }

    private void Update()
    {
        if (_dir == null) return;
        // 第一個畫格時所有外掛都載入完了
        if (!_cleanupHooked)
        {
            _cleanupHooked = true;
            SkipCleanup.Install(Logger);
        }
        LimitFrameRate();
        SpeedUpSettling();
        WriteStatus(false);
    }

    private void LateUpdate()
    {
        if (_dir != null) SpeedUpSettling();
    }

    /// <summary>遊戲會自己把時間速度改回 1，等晃完的期間每個畫格設一次。</summary>
    private void SpeedUpSettling()
    {
        if (_settling) Time.timeScale = SettleSpeed;
    }

    private IEnumerator Settle()
    {
        _settling = true;
        SpeedUpSettling();
        yield return new WaitForSeconds(SettleTime);
        _settling = false;
        Time.timeScale = 1f;
    }

    /// <summary>
    /// 背景桌面上沒有垂直同步擋著，Studio 會用最快速度一直重畫看不到的畫面，把顯示卡吃滿；
    /// 限制畫格率：等工作時只留夠檢查工作的速度，畫圖時限制在 120，載入遊戲時不限制。
    /// GraphicsSettings 等外掛也會改這兩個值，所以每個畫格檢查。
    /// </summary>
    private void LimitFrameRate()
    {
        int fps = _state == "ready" ? IdleFrameRate : _state == "busy" ? BusyFrameRate : -1;
        if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
        if (Application.targetFrameRate != fps) Application.targetFrameRate = fps;
    }

    private void WriteStatus(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && (now - _lastStatus).TotalSeconds < 2) return;
        _lastStatus = now;
        try
        {
            File.WriteAllText(Path.Combine(_dir, "status.txt"), _state + "\n" + now.Ticks);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>KK_CardManager 最後一次更新 heartbeat 的時間；還沒有的話用遊戲啟動的時間。</summary>
    private DateTime LastHeartbeat()
    {
        try
        {
            var file = Path.Combine(_dir, "heartbeat");
            if (File.Exists(file))
            {
                var time = File.GetLastWriteTimeUtc(file);
                return time > _started ? time : _started;
            }
        }
        catch (Exception)
        {
        }
        return _started;
    }

    private IEnumerator Run()
    {
        while (!StudioAPI.StudioLoaded) yield return null;
        // 等其他外掛在 Studio 載入後的初始化做完
        yield return WaitFrames(10);
        SkipCleanup.Active = false;
        _state = "ready";
        WriteStatus(true);
        Logger.LogInfo("Ready, watching " + _dir);

        while (true)
        {
            if (File.Exists(Path.Combine(_dir, "quit")) || DateTime.UtcNow - LastHeartbeat() > HeartbeatTimeout)
            {
                TryDelete(Path.Combine(_dir, "quit"));
                TryDelete(Path.Combine(_dir, "status.txt"));
                // Studio 關閉時預設會先跳到「確定要離開嗎」的畫面，關掉這個檢查才會直接走正常的結束流程
                Manager.Scene.Instance.isGameEndCheck = false;
                ForceExitLater();
                Application.Quit();
                yield break;
            }

            var job = Directory.GetFiles(_dir, "*.job").OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault();
            if (job == null)
            {
                yield return new WaitForSeconds(0.1f);
                continue;
            }

            string[] parts = null;
            DateTime time = DateTime.MinValue;
            try
            {
                time = File.GetLastWriteTimeUtc(job);
                parts = File.ReadAllText(job).Trim('\r', '\n').Split('\t');
            }
            catch (Exception)
            {
            }
            if (parts == null)
            {
                // 可能還在寫入，等一下再讀
                yield return new WaitForSeconds(0.5f);
                continue;
            }
            if (parts.Length < 2)
            {
                TryDelete(job);
                continue;
            }
            bool force = parts.Length > 2 && parts[2] == "force";
            if (force)
            {
                // 舊圖在開始畫時刪掉；中途停下來再回來時不用再重畫一次已經畫好的
                try
                {
                    File.WriteAllText(job, parts[0] + "\t" + parts[1] + "\n");
                    File.SetLastWriteTimeUtc(job, time);
                }
                catch (Exception)
                {
                }
            }
            _job = job;
            _jobTime = time;
            _finished = false;
            _state = "busy";
            WriteStatus(true);
            WriteFile("current.txt", parts[1]);
            yield return RenderCard(parts[0], parts[1], force);
            TryDelete(Path.Combine(_dir, "current.txt"));
            // 畫完了（或畫不出來）才刪掉工作；途中又被排了重畫時留著
            try
            {
                if (_finished && File.Exists(job) && File.GetLastWriteTimeUtc(job) == _jobTime) File.Delete(job);
            }
            catch (Exception)
            {
            }
            _job = null;
            _state = "ready";
            WriteStatus(true);
        }
    }

    private string _job;
    private DateTime _jobTime;
    private bool _finished;

    /// <summary>
    /// 停下正在畫的卡：要關閉、這張卡的工作被刪掉（視窗關掉）或要求重畫，
    /// 或有更新的工作（使用者切到別的視窗）。同一張卡又被排一次（例如切回它的視窗）時繼續畫。
    /// </summary>
    private bool Interrupted()
    {
        try
        {
            if (File.Exists(Path.Combine(_dir, "quit")) || !File.Exists(_job)) return true;
            var own = File.GetLastWriteTimeUtc(_job);
            if (own != _jobTime)
            {
                if (File.ReadAllText(_job).Contains("\tforce")) return true;
                _jobTime = own;
            }
            return Directory.GetFiles(_dir, "*.job")
                .Any(f => !string.Equals(f, _job, StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(f) > _jobTime);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void WriteFile(string name, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(_dir, name), text);
        }
        catch (Exception)
        {
        }
    }

    private static string OutfitFile(string outDir, int i) => Path.Combine(outDir, i + ".png");

    private IEnumerator RenderCard(string cardPath, string outDir, bool force)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            // 已經畫好的服裝留著接著畫；結果檔案、暫存檔和要重畫時的舊圖刪掉
            foreach (var f in Directory.GetFiles(outDir))
                if (force || !f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) File.Delete(f);
        }
        catch (Exception ex)
        {
            Logger.LogWarning("Cannot prepare " + outDir + ": " + ex.Message);
            _finished = true;
            yield break;
        }

        OCIChar chara = null;
        string error = null;
        SkipCleanup.Active = true;
        try
        {
            Studio.Studio.Instance.InitScene(false);
            var type = CardSex(cardPath);
            chara = type == 0 ? AddObjectMale.Add(cardPath) : AddObjectFemale.Add(cardPath);
        }
        catch (Exception ex)
        {
            Logger.LogWarning("Load card " + cardPath + " failed: " + ex);
            error = "載入卡片失敗：" + ex.Message;
        }
        if (chara == null)
        {
            SkipCleanup.Active = false;
            WriteError(outDir, error ?? "載入卡片失敗");
            _finished = true;
            yield break;
        }

        // 等角色和外掛資料（MaterialEditor、KCOX 等）載入完成
        yield return WaitFrames(10);

        int count = chara.charInfo.chaFile.coordinate.Length;
        for (int i = 0; i < count; i++)
        {
            if (File.Exists(OutfitFile(outDir, i))) continue;
            if (Interrupted())
            {
                SkipCleanup.Active = false;
                ClearScene();
                yield break;
            }
            bool ok = true;
            try
            {
                chara.SetCoordinateInfo((ChaFileDefine.CoordinateType)i, true);
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Change outfit " + i + " failed: " + ex.Message);
                ok = false;
            }
            if (!ok) continue;

            yield return WaitFrames(5);
            // 有室外鞋就穿室外鞋，否則穿室內鞋
            var parts = chara.charInfo.nowCoordinate.clothes.parts;
            chara.SetShoesType(parts.Length > 8 && parts[8].id != 0 ? 1 : 0);
            // MaterialEditor 等外掛換完服裝後會再等幾個畫格才套用
            yield return WaitFrames(5);
            yield return Settle();
            yield return new WaitForEndOfFrame();

            try
            {
                // 先寫暫存檔再改名，停下來或關閉時不會留下寫到一半的圖
                var file = OutfitFile(outDir, i);
                File.WriteAllBytes(file + ".tmp", Capture(chara.charInfo));
                File.Move(file + ".tmp", file);
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Capture outfit " + i + " failed: " + ex.Message);
            }
        }

        // 清場景時照常清掉這張卡用過的資源
        SkipCleanup.Active = false;
        ClearScene();
        _finished = true;
        try
        {
            File.WriteAllText(Path.Combine(outDir, "done.txt"), count.ToString());
        }
        catch (Exception)
        {
        }
    }

    private static void ClearScene()
    {
        try
        {
            Studio.Studio.Instance.InitScene(false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>讀卡片的性別（0 男、1 女）；讀不到就當女性。</summary>
    private static int CardSex(string path)
    {
        try
        {
            var file = new ChaFileControl();
            if (file.LoadCharaFile(path, byte.MaxValue, true, false)) return file.parameter.sex;
        }
        catch (Exception)
        {
        }
        return 1;
    }

    /// <summary>
    /// 用 Studio 的主相機（燈光跟著相機）從正面拍角色全身，裁掉周圍的空白。
    /// 身體網格回報的範圍通常比實際大，只靠它取景人物會很小，所以先畫大一點再依實際畫到的範圍裁切。
    /// </summary>
    private static byte[] Capture(ChaControl chara)
    {
        var cam = Camera.main;
        var t = cam.transform;
        var oldPos = t.position;
        var oldRot = t.rotation;
        var oldTarget = cam.targetTexture;
        var oldFlags = cam.clearFlags;
        var oldColor = cam.backgroundColor;
        var oldAspect = cam.aspect;

        var bounds = BodyBounds(chara);
        var center = bounds.center;
        float halfHeight = bounds.extents.y * 1.04f;
        float halfWidth = Mathf.Max(bounds.extents.x, bounds.extents.z) * 1.04f;
        float halfFov = cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
        float distance = Mathf.Max(halfHeight, halfWidth) / Mathf.Tan(halfFov) + bounds.extents.z;

        var forward = chara.transform.forward;
        var rt = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, AntiAliasing);
        // 多重取樣的貼圖要先解析成一般貼圖才能讀
        var resolved = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32);
        var tex = new Texture2D(Size, Size, TextureFormat.RGB24, false);
        Texture2D cropped = null;
        var oldActive = RenderTexture.active;
        try
        {
            t.position = center + forward * distance;
            t.rotation = Quaternion.LookRotation(-forward, Vector3.up);
            cam.aspect = 1f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            // 和服裝視窗預覽框的底色相同（#1E1E20），裁切後留的邊和框融在一起
            cam.backgroundColor = new Color32(0x1E, 0x1E, 0x20, 0xFF);
            cam.targetTexture = rt;
            cam.Render();
            Graphics.Blit(rt, resolved);
            RenderTexture.active = resolved;
            // 只在記憶體裡讀像素、存成 PNG，不用 Apply 把貼圖再傳回顯示卡
            tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);

            var pixels = tex.GetPixels32();
            var area = ContentArea(pixels, Size, Size);
            cropped = new Texture2D(area.width, area.height, TextureFormat.RGB24, false);
            // 直接從讀出來的像素切，不用 GetPixels 另外配一大塊浮點顏色
            var part = new Color32[area.width * area.height];
            for (int y = 0; y < area.height; y++)
                Array.Copy(pixels, (area.y + y) * Size + area.x, part, y * area.width, area.width);
            cropped.SetPixels32(part);
            return cropped.EncodeToPNG();
        }
        finally
        {
            RenderTexture.active = oldActive;
            cam.targetTexture = oldTarget;
            cam.clearFlags = oldFlags;
            cam.backgroundColor = oldColor;
            cam.aspect = oldAspect;
            cam.ResetAspect();
            t.position = oldPos;
            t.rotation = oldRot;
            RenderTexture.ReleaseTemporary(rt);
            RenderTexture.ReleaseTemporary(resolved);
            Destroy(tex);
            if (cropped != null) Destroy(cropped);
        }
    }

    /// <summary>
    /// 畫面上實際有東西的範圍（和角落的背景色不同的像素），四周留一點邊；整張都是背景時傳回整張。
    /// 背景色取角落的像素，不受 Studio 調色等後製效果影響。
    /// </summary>
    private static Area ContentArea(Color32[] pixels, int w, int h)
    {
        var bg = pixels[0];
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                var p = pixels[row + x];
                if (Math.Abs(p.r - bg.r) + Math.Abs(p.g - bg.g) + Math.Abs(p.b - bg.b) <= 12) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0) return new Area(0, 0, w, h);
        int margin = Math.Max(maxX - minX, maxY - minY) / 30 + 4;
        minX = Math.Max(0, minX - margin);
        minY = Math.Max(0, minY - margin);
        maxX = Math.Min(w - 1, maxX + margin);
        maxY = Math.Min(h - 1, maxY + margin);
        return new Area(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>像素範圍（這個版本的 Unity 還沒有 RectInt）。</summary>
    private struct Area
    {
        public readonly int x, y, width, height;

        public Area(int x, int y, int width, int height)
        {
            this.x = x;
            this.y = y;
            this.width = width;
            this.height = height;
        }
    }

    /// <summary>身體的範圍：用身體網格，加上頭髮和衣服的高度，不算飾品（翅膀、武器等會讓畫面變得很小）。</summary>
    private static Bounds BodyBounds(ChaControl chara)
    {
        var renderers = new List<UnityRenderer>();
        if (chara.objBody != null) renderers.AddRange(chara.objBody.GetComponentsInChildren<SkinnedMeshRenderer>(false).Cast<UnityRenderer>());
        if (chara.objHead != null) renderers.AddRange(chara.objHead.GetComponentsInChildren<UnityRenderer>(false));
        if (chara.objHair != null)
            foreach (var h in chara.objHair)
                if (h != null) renderers.AddRange(h.GetComponentsInChildren<UnityRenderer>(false));
        if (chara.objClothes != null)
            foreach (var c in chara.objClothes)
                if (c != null) renderers.AddRange(c.GetComponentsInChildren<UnityRenderer>(false));

        var list = renderers.Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy).ToList();
        if (list.Count == 0) return new Bounds(chara.transform.position + Vector3.up * 0.8f, new Vector3(0.6f, 1.7f, 0.4f));
        var b = list[0].bounds;
        foreach (var r in list.Skip(1)) b.Encapsulate(r.bounds);
        return b;
    }

    private static IEnumerator WaitFrames(int n)
    {
        for (int i = 0; i < n; i++) yield return null;
    }

    private static void WriteError(string outDir, string message)
    {
        try
        {
            File.WriteAllText(Path.Combine(outDir, "error.txt"), message);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 結束流程有時會卡住（例如某個外掛在結束時等不到東西），在看不到的背景桌面上沒人能關掉它，
    /// 會一直佔著記憶體。過一段時間還沒結束就直接結束程序。
    /// </summary>
    private static void ForceExitLater()
    {
        var thread = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(15000);
            try { System.Diagnostics.Process.GetCurrentProcess().Kill(); }
            catch (Exception) { }
        }) { IsBackground = true };
        thread.Start();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
    }
}
