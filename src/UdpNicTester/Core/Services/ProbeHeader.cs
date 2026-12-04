namespace UdpNicTester.Core.Services;

/// <summary>40 字节探测包的解析结果。</summary>
public readonly record struct ProbeHeader(
    uint SessionId,
    ulong Sequence,
    long Timestamp,
    int PayloadSize,
    ushort BurstIndex);
