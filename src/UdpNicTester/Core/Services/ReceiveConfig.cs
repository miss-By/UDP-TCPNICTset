using System.Net;

namespace UdpNicTester.Core.Services;

public sealed class ReceiveConfig
{
    public IPAddress LocalAddress { get; set; } = IPAddress.Any;
    public int Port { get; set; } = 9000;
}
