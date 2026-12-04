namespace UdpNicTester.Core.Services;

/// <summary>按 sessionId + sequence 统计实收 / 缺口 / 乱序重复。</summary>
public sealed class SequenceTracker
{
    private readonly object _gate = new();
    private bool _hasSession;
    private uint _sessionId;
    private ulong _highest;
    private long _received;
    private long _lost;
    private long _outOfOrder;

    public void Reset()
    {
        lock (_gate)
        {
            _hasSession = false;
            _sessionId = 0;
            _highest = 0;
            _received = 0;
            _lost = 0;
            _outOfOrder = 0;
        }
    }

    /// <summary>返回 true 表示这是一个新会话的首包。</summary>
    public bool Observe(uint sessionId, ulong sequence)
    {
        lock (_gate)
        {
            if (!_hasSession || sessionId != _sessionId)
            {
                _hasSession = true;
                _sessionId = sessionId;
                _highest = sequence;
                _received = 1;
                _lost = 0;
                _outOfOrder = 0;
                return true;
            }

            if (sequence > _highest)
            {
                _lost += (long)(sequence - _highest - 1);
                _highest = sequence;
                _received++;
                return false;
            }

            _outOfOrder++;
            return false;
        }
    }

    public Snapshot GetSnapshot()
    {
        lock (_gate)
            return new Snapshot(_hasSession, _sessionId, _highest, _received, _lost, _outOfOrder);
    }

    public readonly record struct Snapshot(
        bool HasSession, uint SessionId, ulong Highest,
        long Received, long Lost, long OutOfOrder);
}
