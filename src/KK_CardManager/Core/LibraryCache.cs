using System.IO;

namespace KK_CardManager.Core;

/// <summary>
/// 讀過的區塊留在記憶體裡，資料夾從開始讀取後沒有任何變動就直接拿來用，切換區塊不用重新掃描。
/// 不分是誰改的（這個程式、遊戲、檔案總管），有變動就作廢，下次重新讀取。
/// <see cref="Find"/> 和 <see cref="Watch"/> 只在同一個執行緒（UI）上呼叫。
/// </summary>
public sealed class LibraryCache : IDisposable
{
    private sealed class Entry : IDisposable
    {
        private readonly FileSystemWatcher _watcher;
        private volatile bool _changed;

        public Library? Library;

        public bool Changed => _changed;

        public Entry(string root)
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            FileSystemEventHandler changed = (_, _) => _changed = true;
            _watcher.Created += changed;
            _watcher.Changed += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (_, _) => _changed = true;
            // 變動太多、緩衝區滿了，或資料夾不見了：不知道漏掉什麼，當作有變動
            _watcher.Error += (_, _) => _changed = true;
            _watcher.EnableRaisingEvents = true;
        }

        public void Dispose() => _watcher.Dispose();
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>讀過而且之後資料夾沒有變動的區塊，沒有時傳回 null。</summary>
    public Library? Find(SectionConfig section, string userData) =>
        _entries.TryGetValue(RootOf(section, userData), out var e) && !e.Changed && e.Library?.Section == section
            ? e.Library
            : null;

    /// <summary>
    /// 讀取區塊前呼叫：從這時開始監看資料夾，讀取途中的變動也會讓結果作廢。
    /// 讀完把結果交給傳回的函式存起來。
    /// </summary>
    public Action<Library> Watch(SectionConfig section, string userData)
    {
        var root = RootOf(section, userData);
        if (_entries.Remove(root, out var old)) old.Dispose();
        Entry entry;
        try
        {
            entry = new Entry(root);
        }
        catch (Exception)
        {
            // 監看不了（例如資料夾不存在）就不存，每次都重新讀取
            return _ => { };
        }
        _entries[root] = entry;
        return lib =>
        {
            // 有讀不到的檔案時不存，下次重試；讀取途中又開始讀同一個區塊的話用後面那次的
            if (lib.Errors.Count == 0 && _entries.GetValueOrDefault(root) == entry) entry.Library = lib;
        };
    }

    /// <summary>全部作廢，用在資料夾沒變但讀法變了的時候（改了類別設定）。</summary>
    public void Clear()
    {
        foreach (var e in _entries.Values) e.Dispose();
        _entries.Clear();
    }

    public void Dispose() => Clear();

    private static string RootOf(SectionConfig section, string userData) =>
        Path.GetFullPath(Path.Combine(userData, section.Path));
}
