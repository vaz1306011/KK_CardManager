using System.IO;
using System.Text.Json;

namespace KK_CardManager.Core;

/// <summary>一張卡在一個動作前後的狀態；Before 為 null 是新增的卡，After 為 null 是刪掉的卡。</summary>
public sealed class CardChange
{
    /// <summary>顯示用的名稱（檔名）。</summary>
    public string Name { get; set; } = "";

    public CardState? Before { get; set; }
    public CardState? After { get; set; }
}

/// <summary>一個資料夾在一個動作前後的狀態。</summary>
public sealed class DirChange
{
    public DirState Before { get; set; } = new();
    public DirState After { get; set; } = new();
}

/// <summary>歷史紀錄裡的一個動作。</summary>
public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Time { get; set; } = DateTime.Now;
    public string Description { get; set; } = "";

    /// <summary>在程式外（遊戲裡、檔案總管）做的變更，是重新讀取資料夾時比對出來的。</summary>
    public bool External { get; set; }

    /// <summary>動作發生的區塊名稱（例如女性角色）。</summary>
    public string Section { get; set; } = "";

    /// <summary>區塊的資料夾；復原後要重新記下這個資料夾的狀態。</summary>
    public string Root { get; set; } = "";

    public List<CardChange> Cards { get; set; } = [];
    public List<DirChange> Dirs { get; set; } = [];
}

/// <summary>
/// 改動卡片的歷史紀錄，可以復原 / 重做，也可以直接回到某個動作之前（像 git 的紀錄）。
/// 存在資料夾裡（history.json 和內容備份），程式重開後還在；最多保留 <see cref="MaxEntries"/> 個動作，
/// 內容備份超過 <see cref="MaxBytes"/> 時從最舊的動作開始丟掉。
/// </summary>
public sealed class CardHistory
{
    public const int MaxEntries = 20;
    public long MaxBytes { get; set; } = 2L << 30;

    private readonly string _file;
    private readonly object _lock = new();

    /// <summary>還沒做完的動作；它們先備份的內容還沒有記進紀錄，清理備份時不能刪掉。</summary>
    private readonly List<Recorder> _open = [];

    public string Dir { get; }
    public BlobStore Blobs { get; }

    /// <summary>由舊到新的動作。</summary>
    public List<HistoryEntry> Entries { get; private set; } = [];

    /// <summary>目前套用到第幾個動作：Entries[..Position] 是做過的，後面的是復原掉、可以重做的。</summary>
    public int Position { get; private set; }

    /// <summary>目前的動作清單和位置（複製一份；在程式外的變更是在背景執行緒加進來的）。</summary>
    public (List<HistoryEntry> Entries, int Position) Read()
    {
        lock (_lock) return ([.. Entries], Position);
    }

    public bool CanUndo => Position > 0;
    public bool CanRedo => Position < Entries.Count;

    public event Action? Changed;

    private sealed class Saved
    {
        public int Position { get; set; }
        public List<HistoryEntry> Entries { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public CardHistory(string dir)
    {
        Dir = dir;
        _file = Path.Combine(dir, "history.json");
        Blobs = new BlobStore(Path.Combine(dir, "blobs"));
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file), Json) is { } s)
            {
                Entries = s.Entries;
                Position = Math.Clamp(s.Position, 0, Entries.Count);
            }
        }
        catch (Exception)
        {
            // 紀錄壞掉就從頭開始
            Entries = [];
            Position = 0;
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Dir);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new Saved { Position = Position, Entries = Entries }, Json));
        File.Move(temp, _file, true);
    }

    /// <summary>開始記錄一個動作；做完後呼叫 <see cref="Recorder.Commit"/>。</summary>
    public Recorder Begin(string description, string section, string root)
    {
        var rec = new Recorder(this, description, section, root);
        lock (_lock) _open.Add(rec);
        return rec;
    }

    private void Close(Recorder rec)
    {
        lock (_lock) _open.Remove(rec);
    }

    /// <summary>加入一個動作：丟掉可以重做的動作，超過上限時丟掉最舊的。</summary>
    public void Add(HistoryEntry entry)
    {
        lock (_lock)
        {
            Entries.RemoveRange(Position, Entries.Count - Position);
            Entries.Add(entry);
            Position = Entries.Count;
            Trim();
            Persist();
        }
        Changed?.Invoke();
    }

    /// <summary>超過動作數或備份容量時丟掉最舊的動作，再清掉沒用到的備份。</summary>
    private void Trim()
    {
        while (Entries.Count > MaxEntries) RemoveOldest();
        while (Entries.Count > 1 && UsedBytes() > MaxBytes) RemoveOldest();
    }

    private void RemoveOldest()
    {
        Entries.RemoveAt(0);
        Position = Math.Max(0, Position - 1);
    }

    private long UsedBytes() => UsedHashes().Sum(h => Blobs.Has(h) ? new FileInfo(Blobs.PathOf(h)).Length : 0);

    private HashSet<string> UsedHashes() => Entries
        .SelectMany(e => e.Cards)
        .SelectMany(c => new[] { c.Before, c.After })
        .Concat(_open.SelectMany(r => r.Pending))
        .Where(s => s is { Stored: true, Hash: not null })
        .Select(s => s!.Hash!)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void Persist()
    {
        Save();
        Blobs.Collect(UsedHashes());
    }

    /// <summary>
    /// 資料夾整個搬走（例如類別改名）後，紀錄裡在 <paramref name="oldDirs"/> 底下的卡片、資料夾和 junction 目標
    /// 換成 <paramref name="newDir"/> 底下的路徑，之後復原、重做才會作用在新的資料夾。
    /// <paramref name="oldDirs"/> 可以同時給原本的路徑和解析 junction 後的真實路徑。
    /// </summary>
    public void MovePaths(IReadOnlyList<string> oldDirs, string newDir)
    {
        string? Map(string? path)
        {
            if (path == null) return null;
            foreach (var old in oldDirs)
            {
                var o = Path.TrimEndingDirectorySeparator(old);
                if (path.Equals(o, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Path.TrimEndingDirectorySeparator(newDir) + path[o.Length..];
            }
            return path;
        }

        bool changed = false;
        lock (_lock)
        {
            void MapState(CardState? state)
            {
                if (state == null) return;
                var mapped = state.Paths.Select(p => Map(p)!).ToList();
                if (mapped.SequenceEqual(state.Paths)) return;
                state.Paths = mapped;
                changed = true;
            }

            void MapDir(DirState state)
            {
                var (path, target) = (Map(state.Path)!, Map(state.Target));
                if (path == state.Path && target == state.Target) return;
                (state.Path, state.Target) = (path, target);
                changed = true;
            }

            foreach (var e in Entries)
            {
                foreach (var c in e.Cards)
                {
                    MapState(c.Before);
                    MapState(c.After);
                }
                foreach (var d in e.Dirs)
                {
                    MapDir(d.Before);
                    MapDir(d.After);
                }
            }
            if (changed) Save();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>從目前位置走到 <paramref name="target"/> 要依序套用的動作（復原時由新到舊）。</summary>
    public List<(HistoryEntry Entry, bool Undo)> StepsTo(int target)
    {
        lock (_lock) return StepsToCore(target);
    }

    private List<(HistoryEntry Entry, bool Undo)> StepsToCore(int target)
    {
        target = Math.Clamp(target, 0, Entries.Count);
        var steps = new List<(HistoryEntry, bool)>();
        for (int i = Position - 1; i >= target; i--) steps.Add((Entries[i], true));
        for (int i = Position; i < target; i++) steps.Add((Entries[i], false));
        return steps;
    }

    /// <summary>
    /// 套用一步之前檢查：要改的卡現在是不是還是紀錄裡的樣子。
    /// 回傳之後被改過、不見了或位置被別的檔案佔用的卡（顯示用的說明）。
    /// </summary>
    public static List<string> Conflicts(HistoryEntry entry, bool undo)
    {
        var result = new List<string>();
        foreach (var c in entry.Cards)
        {
            var (from, to) = undo ? (c.After, c.Before) : (c.Before, c.After);
            if (from == null)
            {
                if (to != null && to.Paths.Any(File.Exists))
                    result.Add($"{c.Name}：位置上已經有檔案了");
            }
            else if (!from.Matches())
            {
                result.Add($"{c.Name}：之後又被改過或不見了");
            }
            if (to is { ContentLost: true })
                result.Add($"{c.Name}：沒有備份到改之前的內容，只能還原位置");
        }
        return result;
    }

    /// <summary>
    /// 套用一步（復原或重做），位置跟著移動並存檔。卡片一張一張處理，失敗的回傳說明，其他的照常完成。
    /// </summary>
    public List<string> Step(HistoryEntry entry, bool undo)
    {
        List<string> errors;
        lock (_lock)
        {
            int index = Entries.IndexOf(entry);
            if (index < 0 || (undo ? index != Position - 1 : index != Position))
                throw new InvalidOperationException("歷史紀錄已經變了，請重新操作");
            errors = Restorer.Apply(entry, undo, Blobs);
            Position += undo ? -1 : 1;
            Persist();
        }
        Changed?.Invoke();
        return errors;
    }

    /// <summary>記錄一個動作：開始時記下相關卡片和資料夾的狀態，做完後再記一次，有變的才存進紀錄。</summary>
    public sealed class Recorder
    {
        private readonly CardHistory _history;
        private readonly HistoryEntry _entry;
        private readonly List<(Card Card, CardState? Before, bool Content)> _cards = [];
        private readonly HashSet<Card> _seen = [];
        private readonly List<string> _roots = [];
        private readonly Dictionary<string, DirState> _dirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Card> _created = [];
        private readonly List<string> _createdDirs = [];
        private Library? _tracked;

        /// <summary>動作開始時記下的狀態（含先備份的內容）。</summary>
        internal IEnumerable<CardState?> Pending => _cards.Select(c => c.Before);

        internal Recorder(CardHistory history, string description, string section, string root)
        {
            _history = history;
            _entry = new HistoryEntry { Description = description, Section = section, Root = root };
        }

        public string Description
        {
            get => _entry.Description;
            set => _entry.Description = value;
        }

        /// <summary>
        /// 記下卡片目前的狀態。<paramref name="content"/> 為 true 表示這個動作會改寫或刪除檔案內容，
        /// 先把內容備份起來。
        /// </summary>
        public Recorder Cards(IEnumerable<Card> cards, bool content = false)
        {
            foreach (var card in cards)
            {
                if (!_seen.Add(card)) continue;
                _cards.Add((card, CardState.Capture(card.Paths, store: content ? _history.Blobs : null), content));
            }
            return this;
        }

        /// <summary>記下資料夾（含底下的資料夾和 junction）目前的狀態；做完後會再看一次同樣的位置。</summary>
        public Recorder Dirs(params string?[] roots)
        {
            foreach (var root in roots)
            {
                if (root == null) continue;
                _roots.Add(root);
                DirState.CaptureTree(root, _dirs);
            }
            return this;
        }

        /// <summary>
        /// 記下區塊在動作途中新建的資料夾（例如加上新的作者），復原時才會一起拿掉，不會留下空的項目。
        /// </summary>
        public Recorder Track(Library lib)
        {
            if (_tracked != null) return this;
            _tracked = lib;
            lib.DirCreated += OnDirCreated;
            return this;
        }

        private void OnDirCreated(string dir) => _createdDirs.Add(dir);

        /// <summary>動作新增的卡（例如匯入）；之後再對它做的事（例如加 tag）都算在新增裡。</summary>
        public void Created(Card card)
        {
            if (_seen.Add(card)) _created.Add(card);
        }

        /// <summary>記下做完後的狀態，有變化就加進歷史紀錄；回傳加進去的動作，沒有變化時回傳 null。</summary>
        public HistoryEntry? Commit()
        {
            try
            {
                return CommitCore();
            }
            finally
            {
                Cancel();
            }
        }

        /// <summary>不記錄這個動作（例如備份失敗、沒有做）。</summary>
        public void Cancel()
        {
            if (_tracked != null) _tracked.DirCreated -= OnDirCreated;
            _history.Close(this);
        }

        private HistoryEntry? CommitCore()
        {
            foreach (var (card, before, content) in _cards)
            {
                var after = CardState.Capture(card.Paths, hash: content);
                if (before == null && after == null) continue;
                if (before != null && after != null && SameState(before, after)) continue;
                _entry.Cards.Add(new CardChange { Name = card.FileName, Before = before, After = after });
            }
            foreach (var card in _created)
            {
                if (CardState.Capture(card.Paths) is { } after)
                    _entry.Cards.Add(new CardChange { Name = card.FileName, After = after });
            }

            var now = new Dictionary<string, DirState>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in _roots) DirState.CaptureTree(root, now);
            foreach (var path in _dirs.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase))
            {
                var before = _dirs.GetValueOrDefault(path) ?? new DirState { Path = path };
                var after = now.GetValueOrDefault(path) ?? new DirState { Path = path };
                if (!before.SameAs(after)) _entry.Dirs.Add(new DirChange { Before = before, After = after });
            }

            var known = new HashSet<string>(_entry.Dirs.Select(d => d.After.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var dir in _createdDirs.Where(d => !_dirs.ContainsKey(d) && known.Add(d) && Directory.Exists(d)))
            {
                _entry.Dirs.Add(new DirChange
                {
                    Before = new DirState { Path = dir },
                    After = new DirState { Path = dir, Exists = true, Url = SiteUrl.Read(dir) },
                });
            }

            if (_entry.Cards.Count == 0 && _entry.Dirs.Count == 0) return null;
            _history.Add(_entry);
            return _entry;
        }

        private static bool SameState(CardState a, CardState b) =>
            // 只改大小寫也算改過
            a.Paths.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(b.Paths.Order(StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal)
            && a.Size == b.Size && a.WriteUtc == b.WriteUtc && a.Url == b.Url && a.ReadOnly == b.ReadOnly
            && (a.Hash == null || b.Hash == null || a.Hash == b.Hash);
    }
}
