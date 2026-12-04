namespace KK_CardManager.Core;

public enum GamePreviewState
{
    /// <summary>沒有開。</summary>
    Off,
    /// <summary>CharaStudio 啟動中（讀模組）。</summary>
    Loading,
    /// <summary>等工作中。</summary>
    Ready,
    /// <summary>正在畫某張卡。</summary>
    Busy,
    /// <summary>開著的途中遊戲被關掉或當掉了。</summary>
    Closed,
    /// <summary>啟動不了（找不到 CharaStudio、BepInEx 等），原因在 <see cref="GamePreview.Error"/>。</summary>
    Failed,
}

/// <summary>
/// 遊戲預覽和背景遊戲的狀態：整個程式只有一個，由主視窗上方的開關控制，服裝視窗跟著它。
/// <see cref="IsOn"/> 是背景遊戲目前有在用；開關本身記在 <see cref="Settings.GamePreviewEnabled"/>。
/// 只在 UI 執行緒上使用。
/// </summary>
public static class GamePreview
{
    /// <summary>剛啟動時這段時間內還沒有狀態不算遊戲關掉了。</summary>
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(10);

    private static string? _gameRoot;
    private static GamePreviewState _offState = GamePreviewState.Off;

    public static bool IsOn { get; private set; }

    /// <summary>這次打開的時間（UTC）。</summary>
    public static DateTime Started { get; private set; }

    /// <summary>上次啟動不了的原因。</summary>
    public static string? Error { get; private set; }

    /// <summary>打開、關閉或換遊戲路徑重開了。</summary>
    public static event Action? Changed;

    /// <summary>
    /// 打開預覽：需要的話安裝外掛，背景的 CharaStudio 沒在執行就啟動。已經用同一個遊戲路徑開著時什麼都不做。
    /// 啟動不了時傳回 false。
    /// </summary>
    public static bool TurnOn(string gameRoot)
    {
        bool sameRoot = string.Equals(_gameRoot, gameRoot, StringComparison.OrdinalIgnoreCase);
        if (IsOn && sameRoot) return true;
        try
        {
            if (IsOn) OutfitRenders.Kill(); // 換了遊戲路徑
            if (!OutfitRenders.IsPluginInstalled(gameRoot))
            {
                OutfitRenders.InstallPlugin(gameRoot);
                OutfitRenders.Kill(); // 還開著的話是舊版外掛
            }
            OutfitRenders.EnsureStudio(gameRoot);
        }
        catch (Exception ex)
        {
            TurnedOff(GamePreviewState.Failed, ex.Message);
            return false;
        }
        _gameRoot = gameRoot;
        IsOn = true;
        Error = null;
        Started = DateTime.UtcNow;
        Changed?.Invoke();
        return true;
    }

    /// <summary>關閉預覽和背景的 CharaStudio。</summary>
    public static void TurnOff()
    {
        if (IsOn) OutfitRenders.Quit();
        TurnedOff(GamePreviewState.Off, null);
    }

    /// <summary>目前的狀態；開著但遊戲已經不在了就停止預覽。</summary>
    public static GamePreviewState Poll() => Poll(DateTime.UtcNow);

    internal static GamePreviewState Poll(DateTime now)
    {
        if (!IsOn) return _offState;
        switch (OutfitRenders.Status())
        {
            case "loading": return GamePreviewState.Loading;
            case "busy": return GamePreviewState.Busy;
            case not null: return GamePreviewState.Ready;
            default:
                if (now - Started <= StartGrace) return GamePreviewState.Loading;
                TurnedOff(GamePreviewState.Closed, null);
                return GamePreviewState.Closed;
        }
    }

    private static void TurnedOff(GamePreviewState state, string? error)
    {
        bool changed = IsOn;
        IsOn = false;
        _offState = state;
        Error = error;
        if (changed) Changed?.Invoke();
    }
}
