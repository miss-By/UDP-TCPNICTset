using System.Diagnostics;

namespace UdpNicTester.Core.Services;

/// <summary>1 秒滑动窗口速率计量；窗口不足 0.2 秒返回全 0。</summary>
public sealed class ThroughputMeter
{
    private readonly Queue<Sample> _samples = new();

    public void Reset() => _samples.Clear();

    public Rate Observe(long packets, long bytes, long lost)
    {
        long now = Stopwatch.GetTimestamp();
        long frequency = Stopwatch.Frequency;
        _samples.Enqueue(new Sample(now, packets, bytes, lost));

        while (_samples.Count > 2 && now - _samples.Peek().Timestamp > frequency)
            _samples.Dequeue();

        var first = _samples.Peek();
        double seconds = (now - first.Timestamp) / (double)frequency;
        if (seconds < 0.2)
            return new Rate(0, 0, 0);

        double pps = (packets - first.Packets) / seconds;
        double mbps = (bytes - first.Bytes) * 8.0 / seconds / 1_000_000.0;
        double lostPerSecond = (lost - first.Lost) / seconds;
        return new Rate(pps, mbps, lostPerSecond);
    }

    private readonly record struct Sample(long Timestamp, long Packets, long Bytes, long Lost);
    public readonly record struct Rate(double PacketsPerSecond, double MegabitsPerSecond, double LostPerSecond);
}
