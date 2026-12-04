using System.Net;

namespace UdpNicTester.Core.Services;

public sealed class SendConfig
{
    public IPAddress LocalAddress { get; set; } = IPAddress.Any;
    public IPEndPoint Remote { get; set; } = new(IPAddress.Loopback, 9000);
    public int PayloadSize { get; set; } = 1400;
    public double IntervalMs { get; set; } = 1;
    public int Burst { get; set; } = 1;
    public double DurationSeconds { get; set; }
}
