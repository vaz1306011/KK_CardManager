using System.IO;
using System.Windows;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 歷史紀錄：每個改動卡片的動作都記下前後的狀態，可以用 Ctrl+Z / Ctrl+Y 復原 / 重做，
/// 也可以在「歷史紀錄…」直接回到某個動作之前。在程式外（遊戲裡、檔案總管）做的變更，
/// 重新讀取或切回這個視窗時比對資料夾的快照找出來，也記進紀錄。
/// </summary>
public partial class MainWindow
{
    private readonly CardHistory _history = new(AppPaths.History);

    private static string SnapshotDir => Path.Combine(AppPaths.History, "snapshots");

    private static GameBackups Backups => new(AppPaths.GameBackups);

    /// <summary>快照的讀寫和比對同時只能有一個，避免剛做完的動作被當成程式外的變更。</summary>
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);

    /// <summary>正在記錄的動作；記錄期間裡面再做的操作都算在同一個動作裡（例如匯入後加 tag）。</summary>
    private CardHistory.Recorder? _recorder;

    private HistoryWindow? _historyWindow;

    /// <summary>
    /// 做一個改動卡片的動作並記進歷史紀錄。<paramref name="content"/> 為 true 表示會改寫或刪除檔案內容，
    /// 先備份；備份失敗就不做。<paramref name="dirs"/> 是動作會改到的資料夾（項目資料夾、最愛項目）。
    /// </summary>
    private bool Record(string description, IEnumerable<Card> cards, Action action, bool content = false, params string?[] dirs)
    {
        if (_lib == null)
        {
            action();
            return true;
        }
        if (_recorder is { } outer)
        {
            outer.Cards(cards, content).Dirs(dirs);
            action();
            return true;
        }

        var rec = _history.Begin(description, _lib.Section.Name, _lib.Root);
        try
        {
            rec.Track(_lib).Cards(cards, content).Dirs(dirs);
        }
        catch (Exception ex)
        {
            rec.Cancel();
            Dialog.Show(this, "無法備份卡片，沒有進行這個動作：" + ex.Message, Title, MessageBoxImage.Warning);
            return false;
        }
        _recorder = rec;
        try
        {
            action();
        }
        finally
        {
            _recorder = null;
            Commit(rec);
        }
        return true;
    }

    /// <summary>記下動作做完後的狀態，並更新快照（之後才不會把這個動作當成程式外的變更）。</summary>
    private void Commit(CardHistory.Recorder rec)
    {
        try
        {
            rec.Commit();
        }
        catch (Exception ex)
        {
            StatusText.Text = "無法記錄歷史：" + ex.Message;
        }
        if (_lib != null) ScheduleSnapshot(_lib.Root);
    }

    /// <summary>「加上作者「A」（3 張）」這類說明的張數部分。</summary>
    private static string CountText(ICollection<Card> cards) => cards.Count > 1 ? $"（{cards.Count} 張）" : $"「{cards.FirstOrDefault()?.FileName}」";

    private readonly HashSet<string> _snapshotPending = new(StringComparer.OrdinalIgnoreCase);
    private Task _snapshotTask = Task.CompletedTask;
    private bool _snapshotRunning;

    /// <summary>在背景重新記下區塊資料夾的快照；連續做很多動作時合併成一次。</summary>
    private void ScheduleSnapshot(string root)
    {
        lock (_snapshotPending)
        {
            _snapshotPending.Add(root);
            // 背景工作還在跑就交給它（它在同一個鎖裡確認沒有待做的才結束）
            if (_snapshotRunning) return;
            _snapshotRunning = true;
            _snapshotTask = Task.Run(async () =>
            {
                while (true)
                {
                    string next;
                    lock (_snapshotPending)
                    {
                        if (_snapshotPending.Count == 0)
                        {
                            _snapshotRunning = false;
                            return;
                        }
                        next = _snapshotPending.First();
                        _snapshotPending.Remove(next);
                    }
                    await _snapshotGate.WaitAsync();
                    try { LibrarySnapshot.Take(next).Save(SnapshotDir, next); }
                    catch (Exception) { }
                    finally { _snapshotGate.Release(); }
                }
            });
        }
    }

    /// <summary>
    /// 比對區塊資料夾和上次記下的快照，在程式外的變更記成一個動作，再記下新的快照。
    /// 第一次（還沒有快照）只記快照。在背景執行緒呼叫。
    /// </summary>
    private HistoryEntry? DetectExternal(string root, string section)
    {
        // 剛做完的動作還沒更新快照的話先等它，不然會被當成程式外的變更
        try { _snapshotTask.Wait(); }
        catch (Exception) { }
        _snapshotGate.Wait();
        try
        {
            var old = LibrarySnapshot.Load(SnapshotDir, root);
            var now = LibrarySnapshot.Take(root);
            HistoryEntry? entry = null;
            if (old != null)
            {
                var changes = LibrarySnapshot.Diff(old, now, Backups, _history.Blobs);
                if (changes.Count > 0)
                {
                    entry = new HistoryEntry
                    {
                        External = true,
                        Description = LibrarySnapshot.Describe(changes),
                        Section = section,
                        Root = root,
                        Cards = changes,
                    };
                    _history.Add(entry);
                }
            }
            now.Save(SnapshotDir, root);
            return entry;
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    /// <summary>資料夾和上次記下的快照不一樣（在程式外改過）。在背景執行緒呼叫。</summary>
    private bool ChangedOutside(string root)
    {
        _snapshotGate.Wait();
        try
        {
            var old = LibrarySnapshot.Load(SnapshotDir, root);
            if (old == null) return false;
            var now = LibrarySnapshot.Take(root).Matching(old);
            return old.Files.Count != now.Files.Count || old.Files.Any(f =>
                !now.Files.TryGetValue(f.Key, out var n) || n.Size != f.Value.Size || n.WriteUtc != f.Value.WriteUtc
                || !n.Paths.SequenceEqual(f.Value.Paths, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    private DateTime _lastOutsideCheck;
    private bool _checkingOutside;

    /// <summary>切回這個視窗時（例如在遊戲裡存了卡）檢查有沒有在程式外改過，有就重新讀取並記進歷史紀錄。</summary>
    private async void Window_Activated(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow - _lastOutsideCheck < TimeSpan.FromSeconds(3)) return;
        await CheckOutsideAsync();
    }

    /// <summary>有在程式外改過就重新讀取區塊（讀取時會把變更記進歷史紀錄），回傳有沒有改過。</summary>
    private async Task<bool> CheckOutsideAsync(bool fromUndo = false)
    {
        // 匯入、復原途中（視窗停用）不檢查，做完會自己更新快照
        if (_lib == null || _checkingOutside || _recorder != null || (!IsEnabled && !fromUndo)) return false;
        _checkingOutside = true;
        _lastOutsideCheck = DateTime.UtcNow;
        try
        {
            var lib = _lib;
            var root = lib.Root;
            await _snapshotTask;
            bool changed = await Task.Run(() => ChangedOutside(root));
            if (!changed || lib != _lib) return false;
            await LoadSectionAsync();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _checkingOutside = false;
        }
    }

    private bool _undoing;

    internal Task UndoAsync() => GoToAsync(() => _history.Position - 1);

    internal Task RedoAsync() => GoToAsync(() => _history.Position + 1);

    /// <summary>回到某個動作之前（歷史紀錄視窗點選）。</summary>
    internal Task GoToBeforeAsync(Guid entryId) => GoToAsync(() =>
    {
        var (entries, position) = _history.Read();
        int i = entries.FindIndex(e => e.Id == entryId);
        return i < 0 ? position : i;
    });

    /// <summary>
    /// 復原 / 重做到指定的位置。先檢查有沒有在程式外改過（有的話先記成一個動作），
    /// 每一步套用前確認卡片還是紀錄裡的樣子，不一樣就先問。
    /// </summary>
    private async Task GoToAsync(Func<int> target)
    {
        if (_undoing || _recorder != null || !IsEnabled) return;
        _undoing = true;
        IsEnabled = false;
        var errors = new List<string>();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? done = null;
        int count = 0;
        try
        {
            await CheckOutsideAsync(fromUndo: true);
            await _snapshotTask;
            foreach (var (entry, undo) in _history.StepsTo(target()))
            {
                var conflicts = await Task.Run(() => CardHistory.Conflicts(entry, undo));
                if (conflicts.Count > 0)
                {
                    var msg = $"要{(undo ? "復原" : "重做")}「{entry.Description}」，但是：\n"
                              + string.Join("\n", conflicts.Take(15))
                              + (conflicts.Count > 15 ? $"\n…等 {conflicts.Count} 張" : "")
                              + "\n\n還是要繼續嗎？會把這些卡改回紀錄裡的樣子（之後的修改會不見）。";
                    if (await Dialog.ShowAsync(this, msg, "歷史紀錄", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                        break;
                }
                errors.AddRange(await Task.Run(() => _history.Step(entry, undo)));
                roots.Add(entry.Root);
                done = (undo ? "已復原：" : "已重做：") + entry.Description;
                count++;
            }
            if (count > 0)
            {
                await _snapshotGate.WaitAsync();
                try
                {
                    await Task.Run(() =>
                    {
                        foreach (var root in roots) LibrarySnapshot.Take(root).Save(SnapshotDir, root);
                    });
                }
                finally
                {
                    _snapshotGate.Release();
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }
        finally
        {
            IsEnabled = true;
            _undoing = false;
        }

        if (count > 0)
        {
            await LoadSectionAsync();
            StatusText.Text = count > 1 ? $"{done}（共 {count} 個動作）" : done;
        }
        if (errors.Count > 0)
            Dialog.Show(this, "部分項目沒有還原：\n" + string.Join("\n", errors.Take(20)), "歷史紀錄", MessageBoxImage.Warning);
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if (_historyWindow != null)
        {
            _historyWindow.Activate();
            return;
        }
        _historyWindow = new HistoryWindow(_history, UndoAsync, RedoAsync, GoToBeforeAsync).Floating(this);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow.Show();
    }

    /// <summary>
    /// 開程式時裝好 / 更新遊戲外掛：它會在遊戲覆寫或刪除卡片前備份，在遊戲裡的修改才能復原。
    /// 遊戲開著（檔案被鎖住）時下次再裝。
    /// </summary>
    private void InstallGamePlugin()
    {
        try
        {
            if (Directory.Exists(Path.Combine(_settings.GameRoot, "BepInEx", "plugins")) && !OutfitRenders.IsPluginInstalled(_settings.GameRoot))
                OutfitRenders.InstallPlugin(_settings.GameRoot);
        }
        catch (Exception)
        {
        }
        _ = Task.Run(() => Backups.Cleanup(TimeSpan.FromDays(14)));
    }
}
