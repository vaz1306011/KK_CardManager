using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KK_CardManager.Core;

namespace KK_CardManager;

/// <summary>
/// 歷史紀錄：由新到舊列出改動卡片的動作（像 git 的紀錄），點一個動作就回到做那件事之前。
/// 復原掉的動作變淡，還可以點它重做回去；做了新的動作後就會丟掉。
/// </summary>
public sealed class HistoryWindow : Window
{
    private readonly CardHistory _history;
    private readonly Func<Task> _undo;
    private readonly Func<Task> _redo;
    private readonly Func<Guid, Task> _goToBefore;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _undoButton = new() { Content = "復原（Ctrl+Z）", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _redoButton = new() { Content = "重做（Ctrl+Y）", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };

    /// <summary>清單裡的一列：動作，或標示目前狀態的分隔線（Entry 為 null）。</summary>
    internal sealed record Row(HistoryEntry? Entry, int Index, bool Undone);

    /// <param name="goToBefore">回到某個動作之前（由主視窗處理檢查、套用和重新讀取）。</param>
    public HistoryWindow(CardHistory history, Func<Task> undo, Func<Task> redo, Func<Guid, Task> goToBefore)
    {
        _history = history;
        _undo = undo;
        _redo = redo;
        _goToBefore = goToBefore;
        Title = "歷史紀錄";
        Width = 620;
        Height = 560;
        MinWidth = 400;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DialogWindow.HideMinMaxButtons(this);

        var hint = new TextBlock
        {
            Text = "點一個動作就回到做那件事之前；變淡的是復原掉的動作，點它可以重做回去。最多保留 " + CardHistory.MaxEntries + " 個動作。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(10, 8, 10, 6),
        };
        var close = new Button { Content = "關閉", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        close.Click += (_, _) => Close();
        _undoButton.Click += async (_, _) => await _undo();
        _redoButton.Click += async (_, _) => await _redo();
        var buttons = new DockPanel { Margin = new Thickness(10, 6, 10, 10), LastChildFill = false };
        buttons.Children.Add(_undoButton);
        buttons.Children.Add(_redoButton);
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);

        var root = new DockPanel();
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(hint);
        root.Children.Add(buttons);
        root.Children.Add(_list);
        Content = root;

        _list.PreviewMouseLeftButtonUp += List_Click;
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is ListBoxItem { Tag: Row { Entry: not null } row })
                await Choose(row);
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.Z) { e.Handled = true; await _undo(); }
            else if (e.Key == Key.Y) { e.Handled = true; await _redo(); }
        };

        _history.Changed += OnChanged;
        Closed += (_, _) => _history.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

    internal IReadOnlyList<Row> Rows { get; private set; } = [];

    private void Refresh()
    {
        var entries = _history.Entries.ToList();
        int position = Math.Min(_history.Position, entries.Count);
        var rows = new List<Row>();
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (i == position - 1) rows.Add(new Row(null, position, false));
            rows.Add(new Row(entries[i], i, i >= position));
        }
        if (position == 0) rows.Add(new Row(null, 0, false));
        Rows = rows;

        _list.Items.Clear();
        foreach (var row in rows) _list.Items.Add(Build(row));
        if (entries.Count == 0)
            _list.Items.Add(new ListBoxItem { Content = "還沒有任何動作", IsEnabled = false, Margin = new Thickness(6) });
        _undoButton.IsEnabled = _history.CanUndo;
        _redoButton.IsEnabled = _history.CanRedo;
    }

    private static ListBoxItem Build(Row row)
    {
        if (row.Entry is not { } e)
        {
            return new ListBoxItem
            {
                Tag = row,
                Focusable = false,
                IsHitTestVisible = false,
                Content = new TextBlock
                {
                    Text = "▶ 目前的狀態",
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.DodgerBlue,
                    Margin = new Thickness(2, 2, 0, 2),
                },
            };
        }

        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        title.Inlines.Add(new System.Windows.Documents.Run(e.Time.ToString("MM/dd HH:mm  ")) { Foreground = Brushes.Gray });
        if (e.External) title.Inlines.Add(new System.Windows.Documents.Run("[程式外] ") { Foreground = Brushes.DarkOrange });
        title.Inlines.Add(new System.Windows.Documents.Run(e.Description));

        var names = e.Cards.Select(c => c.Name).ToList();
        var detail = string.Join("、", names.Take(3)) + (names.Count > 3 ? $" 等 {names.Count} 張" : "");
        if (e.Section.Length > 0) detail = detail.Length > 0 ? $"{e.Section}：{detail}" : e.Section;
        var sub = new TextBlock { Text = detail, Opacity = 0.65, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };

        var panel = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
        panel.Children.Add(title);
        if (detail.Length > 0) panel.Children.Add(sub);

        var tip = e.Description + (names.Count > 0 ? "\n\n" + string.Join("\n", names.Take(20)) + (names.Count > 20 ? $"\n…等 {names.Count} 張" : "") : "");
        return new ListBoxItem
        {
            Tag = row,
            Content = panel,
            Opacity = row.Undone ? 0.45 : 1,
            ToolTip = tip,
            Cursor = Cursors.Hand,
        };
    }

    private async void List_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject)?.FindAncestor<ListBoxItem>() is not { Tag: Row { Entry: not null } row }) return;
        await Choose(row);
    }

    /// <summary>點了一個動作：確認後回到做那件事之前。</summary>
    internal async Task Choose(Row row)
    {
        int target = row.Index;
        int position = _history.Position;
        if (target == position)
        {
            Dialog.Show(this, $"目前就在「{row.Entry!.Description}」之前。", Title);
            return;
        }
        var what = target < position ? $"復原 {position - target} 個動作" : $"重做 {target - position} 個動作";
        if (await Dialog.ShowAsync(this, $"要回到「{row.Entry!.Description}」之前嗎？\n\n會{what}。", Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        await _goToBefore(row.Entry.Id);
    }
}
