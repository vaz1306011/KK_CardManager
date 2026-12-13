using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

public sealed class LibraryCacheTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly LibraryCache _cache = new();
    private readonly SectionConfig _section = TestLibrary.FemaleSection();

    public void Dispose()
    {
        _cache.Dispose();
        _tmp.Dispose();
    }

    private string UserData => TestLibrary.UserData(_tmp);

    /// <summary>建好一張卡的區塊，照主視窗的順序：先監看、再讀取、最後存起來。</summary>
    private Library LoadAndStore()
    {
        TestLibrary.WithOneCard(_tmp);
        var store = _cache.Watch(_section, UserData);
        var lib = TestLibrary.Load(_tmp, _section);
        store(lib);
        return lib;
    }

    /// <summary>變動通知是另外的執行緒送來的，等它作廢。</summary>
    private void AssertInvalidated()
    {
        Assert.True(SpinWait.SpinUntil(() => _cache.Find(_section, UserData) == null, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Unchanged_folder_returns_the_same_library()
    {
        var lib = LoadAndStore();
        // 讀取本身不算變動
        Thread.Sleep(300);
        Assert.Same(lib, _cache.Find(_section, UserData));
    }

    [Fact]
    public void New_card_invalidates()
    {
        var lib = LoadAndStore();
        File.Copy(lib.Cards[0].Paths[0], Path.Combine(lib.InboxDir, "copy.png"));
        AssertInvalidated();
    }

    [Fact]
    public void Deleted_card_invalidates()
    {
        var lib = LoadAndStore();
        File.Delete(lib.Cards[0].Paths[0]);
        AssertInvalidated();
    }

    [Fact]
    public void New_empty_folder_invalidates()
    {
        var lib = LoadAndStore();
        Directory.CreateDirectory(Path.Combine(lib.Root, "作者", "新作者"));
        AssertInvalidated();
    }

    [Fact]
    public void Card_url_change_invalidates()
    {
        var lib = LoadAndStore();
        lib.SetCardUrl(lib.Cards[0], "example.com");
        AssertInvalidated();
    }

    [Fact]
    public void Change_while_loading_invalidates()
    {
        TestLibrary.WithOneCard(_tmp);
        var store = _cache.Watch(_section, UserData);
        var lib = TestLibrary.Load(_tmp, _section);
        File.Delete(lib.Cards[0].Paths[0]);
        store(lib);
        AssertInvalidated();
    }

    [Fact]
    public void Older_load_does_not_replace_a_newer_one()
    {
        TestLibrary.WithOneCard(_tmp);
        var first = _cache.Watch(_section, UserData);
        var second = _cache.Watch(_section, UserData);
        var lib = TestLibrary.Load(_tmp, _section);
        second(lib);
        first(TestLibrary.Load(_tmp, _section));
        Assert.Same(lib, _cache.Find(_section, UserData));
    }

    [Fact]
    public void Missing_folder_is_not_cached()
    {
        var store = _cache.Watch(_section, UserData);
        store(TestLibrary.Load(_tmp, _section));
        Assert.Null(_cache.Find(_section, UserData));
    }

    /// <summary>遊戲的 chara、scene 資料夾常常是指到別處的 junction，經由實際位置改的也要偵測得到。</summary>
    [Fact]
    public void Change_behind_a_root_junction_invalidates()
    {
        var real = _tmp["real"];
        Directory.CreateDirectory(real);
        Directory.CreateDirectory(Path.Combine(UserData, "chara"));
        HardLink.CreateJunction(Path.Combine(UserData, _section.Path), real);
        var lib = LoadAndStore();
        Assert.Same(lib, _cache.Find(_section, UserData));
        File.Delete(Path.Combine(real, Path.GetRelativePath(lib.Root, lib.Cards[0].Paths[0])));
        AssertInvalidated();
    }

    [Fact]
    public void Clear_forgets_everything()
    {
        LoadAndStore();
        _cache.Clear();
        Assert.Null(_cache.Find(_section, UserData));
    }
}
