using System.IO;
using System.Buffers;
using MessagePack;

namespace KK_CardManager.Core;

/// <summary>
/// 不依型別讀寫的 MessagePack 樹，用來改外掛資料裡的少數幾個值。
/// 沒動到的值（數字、字串、bin…）原封不動保留原本的位元組，寫回時只有改過的地方會變。
/// </summary>
public abstract class MsgPackNode
{
    public static MsgPackNode Parse(ReadOnlyMemory<byte> bytes)
    {
        var reader = new MessagePackReader(bytes);
        var node = Read(ref reader, bytes);
        if (!reader.End) throw new InvalidDataException("MessagePack 資料後面有多餘的內容");
        return node;
    }

    private static MsgPackNode Read(ref MessagePackReader reader, ReadOnlyMemory<byte> source)
    {
        switch (reader.NextMessagePackType)
        {
            case MessagePackType.Map:
            {
                int n = reader.ReadMapHeader();
                var map = new MsgPackMap();
                for (int i = 0; i < n; i++)
                {
                    var key = Read(ref reader, source);
                    var value = Read(ref reader, source);
                    map.Entries.Add(new MsgPackEntry(key, value));
                }
                return map;
            }
            case MessagePackType.Array:
            {
                int n = reader.ReadArrayHeader();
                var array = new MsgPackArray();
                for (int i = 0; i < n; i++) array.Items.Add(Read(ref reader, source));
                return array;
            }
            default:
            {
                int start = (int)reader.Consumed;
                reader.Skip();
                return new MsgPackRaw(source[start..(int)reader.Consumed]);
            }
        }
    }

    public byte[] ToBytes()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        Write(ref writer);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    public abstract void Write(ref MessagePackWriter writer);

    /// <summary>整數值；不是整數時傳回 null。</summary>
    public int? AsInt()
    {
        if (this is not MsgPackRaw raw) return null;
        var r = new MessagePackReader(raw.Bytes);
        if (r.NextMessagePackType != MessagePackType.Integer) return null;
        try
        {
            return r.ReadInt32();
        }
        catch (OverflowException)
        {
            return null; // 超出 int 範圍的不會是服裝編號
        }
    }

    /// <summary>字串值；不是字串時傳回 null。</summary>
    public string? AsString()
    {
        if (this is not MsgPackRaw raw) return null;
        var r = new MessagePackReader(raw.Bytes);
        return r.NextMessagePackType == MessagePackType.String ? r.ReadString() : null;
    }

    /// <summary>bin 的內容；不是 bin 時傳回 null。</summary>
    public ReadOnlyMemory<byte>? AsBinary()
    {
        if (this is not MsgPackRaw raw) return null;
        var r = new MessagePackReader(raw.Bytes);
        if (r.NextMessagePackType != MessagePackType.Binary) return null;
        var seq = r.ReadBytes();
        return seq?.ToArray();
    }

    /// <summary>
    /// 整數值換成 f 的結果，並沿用原本的編碼格式（有些外掛固定寫 4 位元組整數，換完要一樣才不會讓檔案多出不必要的差異）。
    /// 不是整數時原樣傳回。
    /// </summary>
    public MsgPackNode MapInt(Func<int, int> f)
    {
        if (AsInt() is not { } value || this is not MsgPackRaw raw) return this;
        int result = f(value);
        if (result == value) return this;
        byte code = raw.Bytes.Span[0];
        return FromWriter((ref MessagePackWriter w) =>
        {
            switch (code)
            {
                case MessagePackCode.Int8 when result is >= sbyte.MinValue and <= sbyte.MaxValue: w.WriteInt8((sbyte)result); break;
                case MessagePackCode.Int16 when result is >= short.MinValue and <= short.MaxValue: w.WriteInt16((short)result); break;
                case MessagePackCode.Int32: w.WriteInt32(result); break;
                case MessagePackCode.Int64: w.WriteInt64(result); break;
                case MessagePackCode.UInt8 when result is >= 0 and <= byte.MaxValue: w.WriteUInt8((byte)result); break;
                case MessagePackCode.UInt16 when result is >= 0 and <= ushort.MaxValue: w.WriteUInt16((ushort)result); break;
                case MessagePackCode.UInt32 when result >= 0: w.WriteUInt32((uint)result); break;
                case MessagePackCode.UInt64 when result >= 0: w.WriteUInt64((ulong)result); break;
                default: w.Write(result); break;
            }
        });
    }

    public static MsgPackRaw Int(int value) => FromWriter((ref MessagePackWriter w) => w.Write(value));

    public static MsgPackRaw String(string value) => FromWriter((ref MessagePackWriter w) => w.Write(value));

    public static MsgPackRaw Binary(byte[] value) => FromWriter((ref MessagePackWriter w) => w.Write(value));

    private delegate void WriteAction(ref MessagePackWriter writer);

    private static MsgPackRaw FromWriter(WriteAction action)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        action(ref writer);
        writer.Flush();
        return new MsgPackRaw(buffer.WrittenSpan.ToArray());
    }
}

public sealed class MsgPackRaw(ReadOnlyMemory<byte> bytes) : MsgPackNode
{
    public ReadOnlyMemory<byte> Bytes { get; } = bytes;

    public override void Write(ref MessagePackWriter writer) => writer.WriteRaw(Bytes.Span);
}

public sealed class MsgPackEntry(MsgPackNode key, MsgPackNode value)
{
    public MsgPackNode Key { get; set; } = key;
    public MsgPackNode Value { get; set; } = value;
}

public sealed class MsgPackMap : MsgPackNode
{
    public List<MsgPackEntry> Entries { get; } = [];

    /// <summary>字串鍵對應的值。</summary>
    public MsgPackNode? this[string key]
    {
        get => Entries.FirstOrDefault(e => e.Key.AsString() == key)?.Value;
        set
        {
            var entry = Entries.FirstOrDefault(e => e.Key.AsString() == key);
            if (entry != null && value != null) entry.Value = value;
        }
    }

    public override void Write(ref MessagePackWriter writer)
    {
        writer.WriteMapHeader(Entries.Count);
        foreach (var e in Entries)
        {
            e.Key.Write(ref writer);
            e.Value.Write(ref writer);
        }
    }
}

public sealed class MsgPackArray : MsgPackNode
{
    public List<MsgPackNode> Items { get; } = [];

    public override void Write(ref MessagePackWriter writer)
    {
        writer.WriteArrayHeader(Items.Count);
        foreach (var item in Items) item.Write(ref writer);
    }
}
