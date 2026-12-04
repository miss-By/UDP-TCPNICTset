namespace UdpNicTester.Core.Services;

/// <summary>
/// Core 层参数校验（纯函数）。UI 层已有相同范围的校验，但 Core 作为可复用库
/// 必须自行拒绝非法参数，否则会在工作线程抛出未捕获异常并终止进程。
/// 规则与 PRD FR-07 / TcpPanel.TryReadParams 保持一致。
/// </summary>
public static class ConfigValidator
{
    public static void Validate(SendConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.LocalAddress is not null, "LocalAddress 不能为空");
        Require(config.Remote is not null, "Remote 不能为空");
        Require(config.PayloadSize is >= 40 and <= 65000, "PayloadSize 必须在 40–65000 字节之间");
        Require(config.IntervalMs is >= 0.2 and <= 60000, "IntervalMs 必须在 0.2–60000 毫秒之间");
        Require(config.Burst is >= 1 and <= 10000, "Burst 必须在 1–10000 之间");
        Require(config.DurationSeconds >= 0, "DurationSeconds 不能为负数");
    }

    public static void Validate(ReceiveConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.LocalAddress is not null, "LocalAddress 不能为空");
        Require(config.Port is >= 1 and <= 65535, "Port 必须在 1–65535 之间");
    }

    public static void Validate(TcpConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Require(config.LocalAddress is not null, "LocalAddress 不能为空");
        Require(config.PayloadSize is >= 8 and <= 1_000_000, "PayloadSize 必须在 8–1000000 字节之间");
        Require(config.IntervalMs is >= 0.2 and <= 60000, "IntervalMs 必须在 0.2–60000 毫秒之间");
        Require(config.Burst is >= 1 and <= 10000, "Burst 必须在 1–10000 之间");
        Require(config.DurationSeconds >= 0, "DurationSeconds 不能为负数");
        if (config.IsClient)
            Require(config.Remote is not null, "客户端 Remote 不能为空");
        else
            Require(config.Port is >= 1 and <= 65535, "服务端 Port 必须在 1–65535 之间");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentOutOfRangeException(message);
    }
}
