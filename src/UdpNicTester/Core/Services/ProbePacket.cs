using System.Buffers.Binary;

namespace UdpNicTester.Core.Services;

/// <summary>
/// 私有 UDP 探测协议。线上字节序为小端；magic 写入后线上字节为 "UDPT"。
/// 头布局（40 字节）：
///   0  uint32 magic, 4 uint16 version, 6 uint16 headerSize,
///   8  uint32 sessionId, 12 uint32 reserved(0),
///   16 uint64 sequence, 24 int64 timestamp, 32 int32 payloadSize(整包长度),
///   36 uint16 burstIndex, 38 uint16 reserved(0), 40+ 填充 0x5A。
/// </summary>
public static class ProbePacket
{
    public const int HeaderSize = 40;
    public const uint Magic = 0x54504455;
    public const ushort Version = 1;
    public const byte PayloadFill = 0x5A;

    public static void Write(byte[] buffer, uint sessionId, ulong sequence, long timestamp, ushort burstIndex)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer.Length < HeaderSize)
            throw new ArgumentException($"buffer 至少需要 {HeaderSize} 字节", nameof(buffer));

        var span = buffer.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(6), HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8), sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(16), sequence);
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(24), timestamp);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(32), buffer.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(36), burstIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(38), 0);

        if (buffer.Length > HeaderSize)
            span.Slice(HeaderSize).Fill(PayloadFill);
    }

    public static bool TryRead(ReadOnlySpan<byte> data, out ProbeHeader header)
    {
        header = default;
        if (data.Length < HeaderSize) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic) return false;
        if (BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4)) != Version) return false;

        header = new ProbeHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8)),
            BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(16)),
            BinaryPrimitives.ReadInt64LittleEndian(data.Slice(24)),
            BinaryPrimitives.ReadInt32LittleEndian(data.Slice(32)),
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(36)));
        return true;
    }
}
