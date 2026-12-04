using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace UdpNicTester.Core.Services;

/// <summary>
/// 发送引擎：UDP socket 绑定所选网卡 IP:0，8 MiB 发送缓冲，后台高优先级线程，
/// 按 Stopwatch 绝对时刻调度（非 Sleep(interval) 累积漂移）。
/// </summary>
public sealed class UdpSendWorker
{
    private const int SendBufferSize = 8 * 1024 * 1024;
    private readonly object _gate = new();
    private Thread? _thread;
    private Socket? _socket;
    private volatile bool _run;
    private long _packets;
    private long _bytes;
    private long _errors;
    private long _scheduleSlips;
    private string _lastError = "";
    private Stopwatch _elapsed = new();

    public bool IsRunning => _run;

    public void Start(SendConfig config)
    {
        ConfigValidator.Validate(config);
        Stop();

        Interlocked.Exchange(ref _packets, 0);
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _errors, 0);
        Interlocked.Exchange(ref _scheduleSlips, 0);
        _lastError = "";

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SendBufferSize = SendBufferSize;
            socket.Bind(new IPEndPoint(config.LocalAddress, 0));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        _elapsed = Stopwatch.StartNew();
        _run = true;
        _thread = new Thread(() => Loop(config, socket))
        {
            IsBackground = true,
            Name = "udp-send",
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

        lock (_gate) _elapsed.Stop();
    }

    public SendSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SendSnapshot(
                Interlocked.Read(ref _packets),
                Interlocked.Read(ref _bytes),
                Interlocked.Read(ref _errors),
                Interlocked.Read(ref _scheduleSlips),
                _lastError,
                _elapsed.Elapsed.TotalSeconds,
                _run);
        }
    }

    private void Loop(SendConfig config, Socket socket)
    {
        WinmmTimer.Begin1Ms();
        try
        {
            var buffer = new byte[config.PayloadSize];
            uint sessionId = (uint)Random.Shared.Next(1, int.MaxValue);
            ulong sequence = 1;
            long frequency = Stopwatch.Frequency;
            long intervalTicks = Math.Max(1, (long)(config.IntervalMs * frequency / 1000.0));
            long start = Stopwatch.GetTimestamp();
            long limit = config.DurationSeconds <= 0
                ? long.MaxValue
                : (long)(config.DurationSeconds * frequency);
            long next = start;

            while (_run)
            {
                for (int i = 0; i < config.Burst && _run; i++)
                {
                    ProbePacket.Write(buffer, sessionId, sequence, Stopwatch.GetTimestamp(),
                        (ushort)Math.Min(i, ushort.MaxValue));
                    try
                    {
                        int sent = socket.SendTo(buffer, config.Remote);
                        Interlocked.Increment(ref _packets);
                        Interlocked.Add(ref _bytes, sent);
                        sequence++;
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.Interrupted && !_run)
                    {
                        break;
                    }
                    catch (SocketException ex)
                    {
                        if (!_run) break;
                        if (_lastError.Length == 0)
                            _lastError = $"{(int)ex.SocketErrorCode} {ex.SocketErrorCode}：{ex.Message}";
                        Interlocked.Increment(ref _errors);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }

                if (Stopwatch.GetTimestamp() - start >= limit) break;

                next += intervalTicks;
                long now = Stopwatch.GetTimestamp();
                if (now - next > 2 * intervalTicks)
                {
                    next = now + intervalTicks;
                    Interlocked.Increment(ref _scheduleSlips);
                }

                while (_run && Stopwatch.GetTimestamp() < next)
                {
                    double remainingMs = (next - Stopwatch.GetTimestamp()) * 1000.0 / frequency;
                    if (remainingMs > 15) Thread.Sleep(10);
                    else if (remainingMs > 2) Thread.Sleep(1);
                    else Thread.SpinWait(40);
                }
            }
        }
        finally
        {
            _run = false;
            lock (_gate) _elapsed.Stop();
            WinmmTimer.End1Ms();
        }
    }

    public readonly record struct SendSnapshot(
        long Packets, long Bytes, long Errors, long ScheduleSlips,
        string LastError, double ElapsedSeconds, bool Running);
}
