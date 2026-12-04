using System.IO;
using System.Windows;
using System.Windows.Threading;
using KK_CardManager.Core;

namespace KK_CardManager;

public partial class MainWindow
{
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// 上方的遊戲預覽開關：開或關只由使用者決定並記在設定裡（遊戲中途關掉或啟動不了也不會自己跳掉），
    /// 開關上的文字顯示背景遊戲的狀態，每秒更新一次。
    /// </summary>
    private void InitGamePreview()
    {
        GamePreview.Changed += UpdatePreviewToggle;
        _previewTimer.Tick += (_, _) => UpdatePreviewToggle();
        _previewTimer.Start();
        UpdatePreviewToggle();
    }

    /// <summary>開關是開著的設定時啟動背景遊戲（開程式、換遊戲路徑時）；啟動不了只顯示在開關上，不跳訊息。</summary>
    private void StartGamePreview()
    {
        if (_settings.GamePreviewEnabled && Directory.Exists(UserData)) GamePreview.TurnOn(_settings.GameRoot);
        UpdatePreviewToggle();
    }

    private void PreviewToggle_Click(object sender, RoutedEventArgs e)
    {
        bool on = PreviewToggle.IsChecked == true;
        _settings.GamePreviewEnabled = on;
        SaveSettings();
        if (!on) GamePreview.TurnOff();
        else if (!GamePreview.TurnOn(_settings.GameRoot))
            Dialog.Show(this, "無法開啟遊戲預覽：" + GamePreview.Error, Title, MessageBoxImage.Warning);
        UpdatePreviewToggle();
    }

    private void UpdatePreviewToggle()
    {
        var state = GamePreview.Poll();
        bool enabled = _settings.GamePreviewEnabled;
        PreviewToggle.IsChecked = enabled;
        // 開著但還沒啟動：還沒選好遊戲路徑
        PreviewToggle.Content = enabled && state == GamePreviewState.Off
            ? "遊戲預覽：未啟動"
            : PreviewText(state, DateTime.UtcNow - GamePreview.Started);
        var tip = "開著時程式一打開就在背景啟動 CharaStudio，檢視服裝時畫出每套服裝在遊戲裡實際的樣子；關掉開關或結束程式時關閉 CharaStudio";
        if (state == GamePreviewState.Closed) tip += "\n\n背景的 CharaStudio 已經關閉，把開關關掉再打開可以重新啟動";
        if (state == GamePreviewState.Failed) tip += "\n\n無法啟動：" + GamePreview.Error;
        if (PreviewToggle.ToolTip as string != tip) PreviewToggle.ToolTip = tip;
    }

    internal static string PreviewText(GamePreviewState state, TimeSpan elapsed) => state switch
    {
        GamePreviewState.Loading => $"遊戲啟動中… {(int)elapsed.TotalSeconds} 秒",
        GamePreviewState.Ready => "遊戲預覽：就緒",
        GamePreviewState.Busy => "遊戲預覽：繪製中",
        GamePreviewState.Closed => "遊戲預覽：已中斷",
        GamePreviewState.Failed => "遊戲預覽：無法啟動",
        _ => "遊戲預覽：關閉",
    };
}
