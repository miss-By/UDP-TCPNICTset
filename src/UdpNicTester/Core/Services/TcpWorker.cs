using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace UdpNicTester.Core.Services;

/// <summary>
/// 独立 TCP 测试引擎。客户端按绝对时刻调度发送（与 UDP 同语义），服务端接受单连接并统计。
/// TCP 无序号概念，故只统计字节/次数/连接错误，不计算缺口与乱序。
/// </summary>
public sealed class TcpWorker
{
    private readonly object _gate = new();
    private Thread? _thread;
    private Socket? _socket;
    private volatile bool _run;
    private long _bytes;
    private long _writes;
    private long _errors;
    private string _lastError = "";
    private Stopwatch _elapsed = new();

    public bool IsRunning => _run;

    public void Start(TcpConfig config)
    {
        ConfigValidator.Validate(config);
        Stop();

        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _writes, 0);
        Interlocked.Exchange(ref _errors, 0);
        _lastError = "";

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            if (config.IsClient)
            {
                // 客户端选"所有网卡"时不显式 Bind，让系统按目标路由自动选源地址；
                // 显式绑定具体 IP 又连接 127.0.0.1 会因源/目的地址不匹配而连不上。
                if (!config.LocalAddress.Equals(IPAddress.Any))
                    socket.Bind(new IPEndPoint(config.LocalAddress, 0));
            }
            else
            {
                socket.Bind(new IPEndPoint(config.LocalAddress, config.Port));
                socket.Listen(4);
            }
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        _elapsed = Stopwatch.StartNew();
        _run = true;
        _thread = new Thread(() => { if (config.IsClient) ClientLoop(config, socket); else ServerLoop(socket); })
        {
            IsBackground = true,
            Name = config.IsClient ? "tcp-send" : "tcp-recv",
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

    public TcpSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new TcpSnapshot(
                Interlocked.Read(ref _writes),
                Interlocked.Read(ref _bytes),
                Interlocked.Read(ref _errors),
                _lastError,
                _elapsed.Elapsed.TotalSeconds,
                _run);
        }
    }

    private void ClientLoop(TcpConfig config, Socket socket)
    {
        try
        {
            // 连接超时 3 秒，避免连不上时 UI 一直卡在"发送中"。
            var connectResult = socket.BeginConnect(config.Remote, null, null);
            if (!connectResult.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(3)))
            {
                socket.Close();
                throw new SocketException((int)SocketError.TimedOut);
            }
            socket.EndConnect(connectResult);

            var buffer = new byte[config.PayloadSize];
            Array.Fill(buffer, (byte)0x5A);
            long frequency = Stopwatch.Frequency;
            long intervalTicks = Math.Max(1, (long)(config.IntervalMs * frequency / 1000.0));
            long start = Stopwatch.GetTimestamp();
            long limit = config.DurationSeconds <= 0 ? long.MaxValue : (long)(config.DurationSeconds * frequency);
            long next = start;

            while (_run)
            {
                for (int i = 0; i < config.Burst && _run; i++)
                {
                    // TCP 是字节流：写入次数作为"包数"口径，只做吞吐统计。
                    BitConverter.TryWriteBytes(buffer.AsSpan(0, 8), (long)Interlocked.Read(ref _writes) + 1);
                    int sent = socket.Send(buffer, SocketFlags.None);
                    Interlocked.Add(ref _bytes, sent);
                    Interlocked.Increment(ref _writes);
                }

                if (Stopwatch.GetTimestamp() - start >= limit) break;

                next += intervalTicks;
                long now = Stopwatch.GetTimestamp();
                if (now - next > 2 * intervalTicks) next = now + intervalTicks;

                while (_run && Stopwatch.GetTimestamp() < next)
                {
                    double remainingMs = (next - Stopwatch.GetTimestamp()) * 1000.0 / frequency;
                    if (remainingMs > 15) Thread.Sleep(10);
                    else if (remainingMs > 2) Thread.Sleep(1);
                    else Thread.SpinWait(40);
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            if (_run) RecordError(ex.Message);
        }
        finally
        {
            _run = false;
            lock (_gate) _elapsed.Stop();
        }
    }

    private void ServerLoop(Socket listener)
    {
        try
        {
            using var client = listener.Accept();
            var buffer = new byte[64 * 1024];
            while (_run)
            {
                int received = client.Receive(buffer);
                if (received == 0) break;
                Interlocked.Add(ref _bytes, received);
                Interlocked.Increment(ref _writes);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            if (_run) RecordError(ex.Message);
        }
        finally
        {
            _run = false;
            lock (_gate) _elapsed.Stop();
        }
    }

    private void RecordError(string message)
    {
        if (_lastError.Length == 0) _lastError = message;
        Interlocked.Increment(ref _errors);
    }

    public readonly record struct TcpSnapshot(
        long Writes, long Bytes, long Errors, string LastError, double ElapsedSeconds, bool Running);
}
