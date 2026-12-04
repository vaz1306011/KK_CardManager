using System.IO;
using KK_CardManager.Core;
using KK_CardManager.Tests.TestUtil;
using MessagePack;

namespace KK_CardManager.Tests.Core;

/// <summary>改外掛資料用的 MessagePack 樹：沒動到的地方位元組不變，改過的整數沿用原本的格式。</summary>
public sealed class MsgPackNodeTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void 讀進來再寫出去位元組完全相同()
    {
        // 同一個數字用不同格式寫，寫回時要照原樣
        var bytes = FakeCard.Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(3);
            w.WriteInt32(1);
            w.Write(1.5f);
            w.Write("清單");
            w.WriteArrayHeader(3);
            w.WriteInt64(2);
            w.Write(new byte[] { 1, 2, 3 });
            w.WriteNil();
            w.WriteUInt8(3);
            w.Write(true);
        });
        Assert.Equal(bytes, MsgPackNode.Parse(bytes).ToBytes());
    }

    [Fact]
    public void 後面有多餘的資料時丟出例外()
    {
        Assert.Throws<InvalidDataException>(() => MsgPackNode.Parse(new byte[] { 0x01, 0x02 }));
    }

    [Theory]
    [InlineData(MessagePackCode.Int32)]
    [InlineData(MessagePackCode.Int16)]
    [InlineData(MessagePackCode.UInt8)]
    [InlineData(MessagePackCode.Int64)]
    public void 換整數值時沿用原本的格式(byte code)
    {
        var bytes = FakeCard.Pack((ref MessagePackWriter w) =>
        {
            switch (code)
            {
                case MessagePackCode.Int32: w.WriteInt32(3); break;
                case MessagePackCode.Int16: w.WriteInt16(3); break;
                case MessagePackCode.UInt8: w.WriteUInt8(3); break;
                default: w.WriteInt64(3); break;
            }
        });
        var mapped = (MsgPackRaw)MsgPackNode.Parse(bytes).MapInt(i => i + 2);
        Assert.Equal(code, mapped.Bytes.Span[0]);
        Assert.Equal(bytes.Length, mapped.Bytes.Length);
        Assert.Equal(5, mapped.AsInt());
    }

    [Fact]
    public void 不是整數時MapInt不改()
    {
        var node = MsgPackNode.String("abc");
        Assert.Same(node, node.MapInt(i => i + 1));
    }

    [Fact]
    public void 超出int範圍的整數不當成整數()
    {
        var node = MsgPackNode.Parse(FakeCard.Pack((ref MessagePackWriter w) => w.Write(uint.MaxValue)));
        Assert.Null(node.AsInt());
        Assert.Same(node, node.MapInt(i => i + 1));
    }

    [Fact]
    public void 用字串鍵讀寫map()
    {
        var map = (MsgPackMap)MsgPackNode.Parse(FakeCard.Pack((ref MessagePackWriter w) =>
        {
            w.WriteMapHeader(1);
            w.Write("coordinateType");
            w.Write(3);
        }));
        map["coordinateType"] = MsgPackNode.Int(0);
        map["不存在"] = MsgPackNode.Int(1); // 不存在的鍵不新增
        Assert.Equal(0, map["coordinateType"]!.AsInt());
        Assert.Null(map["不存在"]);
        Assert.Single(map.Entries);
    }

    [Fact]
    public void 重排後把畫好的預覽圖照新順序複製()
    {
        var oldDir = _tmp["old"];
        var newDir = _tmp["new"];
        _tmp.Write(Path.Combine("old", "0.png"), [0]);
        _tmp.Write(Path.Combine("old", "1.png"), [1]);
        _tmp.Write(Path.Combine("old", "2.png"), [2]);
        _tmp.Write(Path.Combine("old", "done.txt"), []);

        OutfitRenders.CopyReordered(oldDir, newDir, [2, 0, 1]);

        Assert.Equal([2], File.ReadAllBytes(Path.Combine(newDir, "0.png")));
        Assert.Equal([0], File.ReadAllBytes(Path.Combine(newDir, "1.png")));
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(newDir, "2.png")));
        Assert.True(OutfitRenders.IsDone(newDir));
    }

    [Fact]
    public void 預覽圖還沒畫完時不複製()
    {
        var oldDir = _tmp["old"];
        _tmp.Write(Path.Combine("old", "0.png"), [0]);
        OutfitRenders.CopyReordered(oldDir, _tmp["new"], [0]);
        Assert.False(Directory.Exists(_tmp["new"]));
    }
}
