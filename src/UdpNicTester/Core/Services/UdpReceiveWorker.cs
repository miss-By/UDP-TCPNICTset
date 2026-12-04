using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace UdpNicTester.Core.Services;

/// <summary>
/// 接收引擎：绑定所选网卡 IP:端口（或 0.0.0.0），SO_REUSEADDR + 16 MiB 接收缓冲，
/// SIO_UDP_CONNRESET 屏蔽 ICMP 端口不可达，64 KiB ReceiveFrom 循环。
/// </summary>
public sealed class UdpReceiveWorker
{
    private const int ReceiveBufferSize = 16 * 1024 * 1024;
    private const int SioUdpConnReset = -1744830452;
    private readonly SequenceTracker _tracker = new();
    private Thread? _thread;
    private Socket? _socket;
    private volatile bool _run;
    private long _bytes;
    private long _foreign;
    private string _lastFrom = "";
    private Stopwatch _elapsed = new();

    public bool IsRunning => _run;

    public void Start(ReceiveConfig config)
    {
        ConfigValidator.Validate(config);
        Stop();
        _tracker.Reset();
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _foreign, 0);
        _lastFrom = "";

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.ReceiveBufferSize = ReceiveBufferSize;
            if (OperatingSystem.IsWindows())
                socket.IOControl(SioUdpConnReset, new byte[4], null);
            socket.Bind(new IPEndPoint(config.LocalAddress, config.Port));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        _elapsed = Stopwatch.StartNew();
        _run = true;
        _thread = new Thread(() => Loop(socket))
        {
            IsBackground = true,
            Name = "udp-recv",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        var socket = Interlocked.Exchange(ref _socket, null);
        try { socket?.Close(); } catch (SocketException) { /* 已关闭 */ }

        var thread = _thread;
        if (thread is not null && thread.IsAlive && !ReferenceEquals(thread, Thread.CurrentThread))
            thread.Join(2000);
        _thread = null;
        _elapsed.Stop();
    }

    public ReceiveSnapshot Snapshot()
    {
        var seq = _tracker.GetSnapshot();
        return new ReceiveSnapshot(
            seq.Received, seq.Lost, seq.OutOfOrder, seq.Highest, seq.HasSession,
            Interlocked.Read(ref _bytes), Interlocked.Read(ref _foreign),
            _lastFrom, _elapsed.Elapsed.TotalSeconds, _run);
    }

    private void Loop(Socket socket)
    {
        var buffer = new byte[65536];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (_run)
            {
                int received;
                try
                {
                    received = socket.ReceiveFrom(buffer, ref remote);
                }
                catch (SocketException)
                {
                    if (!_run) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (remote is IPEndPoint ep) _lastFrom = ep.ToString();

                if (!ProbePacket.TryRead(buffer.AsSpan(0, received), out var header))
                {
                    Interlocked.Increment(ref _foreign);
                    continue;
                }

                _tracker.Observe(header.SessionId, header.Sequence);
                Interlocked.Add(ref _bytes, received);
            }
        }
        finally
        {
            _run = false;
            _elapsed.Stop();
        }
    }

    public readonly record struct ReceiveSnapshot(
        long Received, long Lost, long OutOfOrder, ulong Highest, bool HasSession,
        long Bytes, long Foreign, string LastFrom, double ElapsedSeconds, bool Running);
}
