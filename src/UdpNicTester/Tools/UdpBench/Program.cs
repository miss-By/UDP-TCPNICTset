// UdpBench - controlled experiment: measure pure SendTo throughput ceiling
// by changing ONLY the egress path (loopback / USB NIC / WLAN).
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
if (argv.Length < 3)
{
    Console.WriteLine("USAGE: UdpBench <targetIp> <targetPort> <bindIp|*> [count=50000] [size=1200]");
    return;
}

string targetIp = argv[0];
int port = int.Parse(argv[1]);
string bindIp = argv[2];
int count = argv.Length > 3 ? int.Parse(argv[3]) : 50000;
int size = argv.Length > 4 ? int.Parse(argv[4]) : 1200;
var target = new IPEndPoint(IPAddress.Parse(targetIp), port);

// If target is a local address, start a local receiver so the socket never
// sees ICMP port-unreachable (which would distort SendTo timing).
bool isLocal = targetIp == "127.0.0.1" ||
    Dns.GetHostAddresses(Dns.GetHostName()).Any(a =>
        a.AddressFamily == AddressFamily.InterNetwork && a.ToString() == targetIp);
Socket recvSock = null;
if (isLocal)
{
    recvSock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    recvSock.ReceiveBufferSize = 16 * 1024 * 1024;
    SetConnReset(recvSock);
    recvSock.Bind(new IPEndPoint(IPAddress.Parse(targetIp), port));
    _ = Task.Run(() =>
    {
        var buf = new byte[65536];
        while (true) { try { recvSock.Receive(buf); } catch { break; } }
    });
}

using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
sock.SendBufferSize = 8 * 1024 * 1024;
SetConnReset(sock);
if (bindIp != "*")
    sock.Bind(new IPEndPoint(IPAddress.Parse(bindIp), 0));

byte[] payload = new byte[size];
Array.Fill(payload, (byte)0x5A);

for (int i = 0; i < 5000; i++) sock.SendTo(payload, target); // warmup JIT + route cache

var sw = Stopwatch.StartNew();
for (int i = 0; i < count; i++) sock.SendTo(payload, target);
sw.Stop();

double sec = sw.Elapsed.TotalSeconds;
Console.WriteLine($"RESULT target={targetIp}:{port} bind={bindIp} count={count} size={size} local_recv={isLocal}");
Console.WriteLine($"elapsed_ms={sw.ElapsedMilliseconds} pps={count / sec:F0} us_per_pkt={sec * 1e6 / count:F2}");
recvSock?.Close();

static void SetConnReset(Socket s)
{
    try { s.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { /* best effort */ }
}
