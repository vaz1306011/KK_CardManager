using System.Text;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;

namespace KK_CardManager.Tests.Core;

public sealed class SceneTimeTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>場景卡後面接 Timeline 的 XML，再接 <paramref name="after"/> 個位元組的其他外掛資料。</summary>
    private static byte[] Scene(string duration, int after = 0) =>
    [
        .. FakeCard.Scene(),
        .. Encoding.UTF8.GetBytes($"<root duration=\"{duration}\" blockLength=\"1\" divisions=\"8\" timeScale=\"1\"></root>"),
        .. new byte[after],
    ];

    [Theory]
    [InlineData("10", 10)]
    [InlineData("0.35", 0.35)]
    [InlineData("655", 655)]
    public void 讀出Timeline的動畫長度(string duration, double expected)
    {
        Assert.Equal(expected, SceneTime.Read(_tmp.Write("a.png", Scene(duration))));
    }

    [Fact]
    public void 沒有Timeline資料時為null()
    {
        Assert.Null(SceneTime.Read(_tmp.Write("a.png", FakeCard.Scene())));
    }

    [Fact]
    public void 資料跨在分段交界上也找得到()
    {
        // 段落很小、後面的資料長度各種都試，讓要找的字串落在每一個交界位置
        for (int after = 0; after < 200; after++)
            Assert.Equal(12.5, SceneTime.Read(_tmp.Write($"{after}.png", Scene("12.5", after)), chunkSize: 64));
    }

    [Theory]
    [InlineData(0.35, "00:00")]
    [InlineData(10, "00:10")]
    [InlineData(10.4, "00:10")]
    [InlineData(65.5, "01:06")]
    [InlineData(59.6, "01:00")]
    [InlineData(655, "10:55")]
    public void 顯示成分和秒(double seconds, string expected)
    {
        Assert.Equal(expected, SceneTime.Format(seconds));
    }

    [Fact]
    public void 卡片改寫後快取重新讀取()
    {
        var path = _tmp.Write("a.png", Scene("10"));
        Assert.Equal(10, SceneTimeCache.Get(path));
        _tmp.Write("a.png", Scene("123"));
        Assert.Equal(123, SceneTimeCache.Get(path));
    }
}
