using System.Net;

namespace UdpNicTester.Core.Services;

/// <summary>TCP 模式：客户端连接服务端持续打流，服务端接受连接并统计吞吐。</summary>
public sealed class TcpConfig
{
    /// <summary>true=客户端（连接目标并发送）；false=服务端（监听并接收）。</summary>
    public bool IsClient { get; set; } = true;
    public IPAddress LocalAddress { get; set; } = IPAddress.Any;
    public IPEndPoint Remote { get; set; } = new(IPAddress.Loopback, 19002);
    public int Port { get; set; } = 19002;
    public int PayloadSize { get; set; } = 1200;
    public double IntervalMs { get; set; } = 1;
    public int Burst { get; set; } = 10;
    public double DurationSeconds { get; set; } = 10;
}
