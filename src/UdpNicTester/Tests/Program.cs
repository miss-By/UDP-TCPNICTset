using System.Net;
using System.Text;
using UdpNicTester.Core.Export;
using UdpNicTester.Core.Services;

namespace UdpNicTester.Tests;

/// <summary>零 NuGet 依赖的断言式自检：dotnet run --project Tests 即可离线跑。</summary>
internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Run("ProbePacket 字段往返一致", ProbePacketRoundTrip);
        Run("ProbePacket magic/version/headerSize 常量与线上字节", ProbePacketConstants);
        Run("ProbePacket 拒绝短包 / 错 magic / 错 version", ProbePacketRejects);
        Run("ProbePacket 载荷填充 0x5A", ProbePacketPadding);
        Run("SequenceTracker 首包建立会话", SequenceFirstPacket);
        Run("SequenceTracker 缺口与乱序计数", SequenceGapsAndDuplicates);
        Run("SequenceTracker 换 session 重置", SequenceNewSession);
        Run("SequenceTracker 线程安全（并发 Observe）", SequenceConcurrency);
        Run("ThroughputMeter 1 秒窗口速率", ThroughputWindow);
        Run("NicCatalog.SameSubnet 掩码判断", SameSubnet);
        Run("NicCatalog.IsLocalAddress", IsLocalAddress);
        Run("NicAddress 显示文本（所有网卡下拉项回归）", NicAddressDisplayText);
        Run("ReportExporter 三种格式", ReportFormats);
        Run("UDP 引擎回环冒烟（真实 socket）", UdpLoopbackSmoke);
        Run("UDP 所有网卡绑定 0.0.0.0 收包（真实 socket）", UdpAnyBindSmoke);
        Run("TCP 引擎回环冒烟（真实 socket）", TcpLoopbackSmoke);

        // 以下为安全审查补齐的失败路径 / 边界 / 注入场景（详见 SECURITY-REVIEW.md）
        Run("ProbePacket 篡改 headerSize 仍被接受（现状记录/P2）", HeaderSizeNotValidated);
        Run("ProbePacket 非零保留字段仍被接受（现状记录/P2）", ReservedNotValidated);
        Run("ProbePacket payloadSize 与包长不符仍被接受（现状记录/P1）", PayloadSizeNotValidated);
        Run("ProbePacket 超长输入安全拒绝", OversizeSafe);
        Run("SequenceTracker 外部 sessionId 可清零统计（现状记录/P1）", SessionHijackResetsStats);
        Run("SequenceTracker 序号 0 边界不溢出", SequenceZeroBoundary);
        Run("NicCatalog.SameSubnet /31 /32 / IPv6 边界", SameSubnetBoundaries);
        Run("ReportExporter CSV 公式注入现状记录（P3）", CsvFormulaStatus);
        Run("非本工具 UDP 包计入 Foreign（FR-05 验收）", ForeignPacketIntegration);
        Run("TCP 客户端连接被拒记录错误（失败路径）", TcpRefusedRecordsError);
        Run("TCP 服务端端口占用快速失败（失败路径）", TcpPortInUseFails);
        Run("Stop 幂等且可重复调用（资源清理）", StopIdempotent);
        Run("Core 层拒绝非法配置（权限拒绝场景）", ConfigRejectsInvalid);
        Run("Core 层接受合法配置（成功路径）", ConfigAcceptsValid);

        Console.WriteLine();
        Console.WriteLine($"结果：{_passed} 通过，{_failed} 失败");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void UdpLoopbackSmoke()
    {
        using var probe = new System.Net.Sockets.UdpClient(0);
        int port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();

        var receiver = new UdpReceiveWorker();
        var sender = new UdpSendWorker();
        try
        {
            receiver.Start(new ReceiveConfig { LocalAddress = IPAddress.Loopback, Port = port });
            sender.Start(new SendConfig
            {
                LocalAddress = IPAddress.Loopback,
                Remote = new IPEndPoint(IPAddress.Loopback, port),
                PayloadSize = 1400,
                IntervalMs = 1,
                Burst = 2,
                DurationSeconds = 0.5
            });

            Thread.Sleep(1500);
            var sent = sender.Snapshot();
            var recv = receiver.Snapshot();
            Check(sent.Packets > 0, $"应发出包，实际 {sent.Packets}");
            Check(recv.Received > 0, $"应收到包，实际 {recv.Received}");
            Check(recv.Foreign == 0, $"不应有非法包，实际 {recv.Foreign}");
            Check(recv.Lost == 0 && recv.OutOfOrder == 0, $"不应有缺口/乱序，实际 {recv.Lost}/{recv.OutOfOrder}");
        }
        finally
        {
            sender.Stop();
            receiver.Stop();
        }
    }

    /// <summary>复现"所有网卡收不到包"：绑定 0.0.0.0，发到本机实际网卡 IP 与 127.0.0.1。</summary>
    private static void UdpAnyBindSmoke()
    {
        using var probe = new System.Net.Sockets.UdpClient(0);
        int port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();

        var receiver = new UdpReceiveWorker();
        try
        {
            receiver.Start(new ReceiveConfig { LocalAddress = IPAddress.Any, Port = port });

            // 两条路径都发：本机实际网卡 IP（跨网卡路径）+ 回环
            var localIps = NicCatalog.List().Where(n => n.IsUp).Select(n => n.Address).Distinct().ToList();
            var targets = new List<IPAddress> { IPAddress.Loopback };
            targets.AddRange(localIps);
            ulong sequence = 1;
            foreach (var target in targets)
            {
                using var sender = new System.Net.Sockets.UdpClient();
                var packet = new byte[1400];
                ProbePacket.Write(packet, 0x41424344, sequence++, DateTime.UtcNow.Ticks, 0);
                sender.Send(packet, packet.Length, new System.Net.IPEndPoint(target, port));
            }

            Thread.Sleep(800);
            var snap = receiver.Snapshot();
            Check(snap.Received >= 2,
                $"绑定 0.0.0.0 应收到所有目标包，实际 Received={snap.Received}, Foreign={snap.Foreign}, 目标={string.Join(",", targets)}");
            Check(snap.Foreign == 0, $"私有头包不应计入 Foreign，实际 {snap.Foreign}");
        }
        finally
        {
            receiver.Stop();
        }
    }

    private static void TcpLoopbackSmoke()
    {
        // 选一个空闲端口
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var server = new TcpWorker();
        var client = new TcpWorker();
        try
        {
            server.Start(new TcpConfig
            {
                IsClient = false,
                LocalAddress = IPAddress.Loopback,
                Port = port
            });
            Thread.Sleep(100);
            client.Start(new TcpConfig
            {
                IsClient = true,
                LocalAddress = IPAddress.Loopback,
                Remote = new IPEndPoint(IPAddress.Loopback, port),
                PayloadSize = 1200,
                IntervalMs = 1,
                Burst = 2,
                DurationSeconds = 0.5
            });

            Thread.Sleep(1500);
            var sent = client.Snapshot();
            var recv = server.Snapshot();
            Check(sent.Writes > 0, $"TCP 应有写入，实际 {sent.Writes}");
            Check(recv.Bytes > 0, $"TCP 服务端应收到字节，实际 {recv.Bytes}");
            Check(recv.Bytes == sent.Bytes, $"TCP 收发字节应一致，实际 收 {recv.Bytes} / 发 {sent.Bytes}");
        }
        finally
        {
            client.Stop();
            server.Stop();
        }
    }

    private static void ProbePacketRoundTrip()
    {
        var buffer = new byte[1400];
        ProbePacket.Write(buffer, 0xDEADBEEF, 42, 123456789L, 7);
        Check(ProbePacket.TryRead(buffer, out var h), "TryRead 应成功");
        Check(h.SessionId == 0xDEADBEEF, "SessionId");
        Check(h.Sequence == 42, "Sequence");
        Check(h.Timestamp == 123456789L, "Timestamp");
        Check(h.PayloadSize == 1400, "PayloadSize 应为整包长度");
        Check(h.BurstIndex == 7, "BurstIndex");
    }

    private static void ProbePacketConstants()
    {
        Check(ProbePacket.Magic == 0x54504455, "magic 常量");
        Check(ProbePacket.Version == 1, "version 常量");
        Check(ProbePacket.HeaderSize == 40, "headerSize 常量");
        var buffer = new byte[40];
        ProbePacket.Write(buffer, 1, 1, 0, 0);
        Check(Encoding.ASCII.GetString(buffer, 0, 4) == "UDPT", "线上 magic 字节应为 UDPT");
        Check(BitConverter.ToUInt16(buffer, 4) == 1, "version 字段");
        Check(BitConverter.ToUInt16(buffer, 6) == 40, "headerSize 字段");
        Check(BitConverter.ToUInt32(buffer, 12) == 0, "保留字段 12");
        Check(BitConverter.ToUInt16(buffer, 38) == 0, "保留字段 38");
    }

    private static void ProbePacketRejects()
    {
        Check(!ProbePacket.TryRead(new byte[39], out _), "短包必须拒绝");
        var bad = new byte[40];
        ProbePacket.Write(bad, 1, 1, 0, 0);
        bad[0] ^= 0xFF;
        Check(!ProbePacket.TryRead(bad, out _), "错误 magic 必须拒绝");
        ProbePacket.Write(bad, 1, 1, 0, 0);
        bad[4] = 2;
        Check(!ProbePacket.TryRead(bad, out _), "错误 version 必须拒绝");
    }

    private static void ProbePacketPadding()
    {
        var buffer = new byte[64];
        Array.Fill(buffer, (byte)0);
        ProbePacket.Write(buffer, 1, 1, 0, 0);
        Check(buffer.Skip(40).All(b => b == 0x5A), "偏移 40 后必须全为 0x5A");
    }

    private static void SequenceFirstPacket()
    {
        var tracker = new SequenceTracker();
        Check(tracker.Observe(100, 1000), "首包应返回 true");
        var s = tracker.GetSnapshot();
        Check(s.HasSession && s.SessionId == 100 && s.Highest == 1000, "会话建立");
        Check(s.Received == 1 && s.Lost == 0 && s.OutOfOrder == 0, "首包计数");
    }

    private static void SequenceGapsAndDuplicates()
    {
        var tracker = new SequenceTracker();
        tracker.Observe(1, 10);
        tracker.Observe(1, 11);
        tracker.Observe(1, 15);
        var s = tracker.GetSnapshot();
        Check(s.Lost == 3, $"缺口应为 3，实际 {s.Lost}");
        Check(s.Received == 3, $"实收应为 3，实际 {s.Received}");
        Check(!tracker.Observe(1, 15) && !tracker.Observe(1, 9), "重复/乱序应返回 false");
        s = tracker.GetSnapshot();
        Check(s.OutOfOrder == 2, $"乱序应为 2，实际 {s.OutOfOrder}");
        Check(s.Received == 3, "乱序不应增加实收");
    }

    private static void SequenceNewSession()
    {
        var tracker = new SequenceTracker();
        tracker.Observe(1, 10);
        tracker.Observe(1, 20);
        Check(tracker.Observe(2, 1), "换 session 应重新开始");
        var s = tracker.GetSnapshot();
        Check(s.SessionId == 2 && s.Highest == 1 && s.Lost == 0 && s.OutOfOrder == 0, "换 session 后计数清零");
        tracker.Reset();
        Check(!tracker.GetSnapshot().HasSession, "Reset 后无会话");
    }

    private static void SequenceConcurrency()
    {
        var tracker = new SequenceTracker();
        tracker.Observe(7, 0);
        Parallel.For(1, 5001, i => tracker.Observe(7, (ulong)i));
        var s = tracker.GetSnapshot();
        // 水位线语义：晚到包不回补缺口，因此并发乱序时 lost 会增长（与原程序一致）。
        Check(s.Highest == 5000 && s.Received + s.OutOfOrder == 5001,
            $"并发守恒应满足 highest=5000 且实收+乱序=5001，实际 {s.Highest}/{s.Received}+{s.OutOfOrder}");
    }

    private static void ThroughputWindow()
    {
        var meter = new ThroughputMeter();
        var zero = meter.Observe(10, 1000, 0);
        Check(zero.PacketsPerSecond == 0, "首样本窗口不足应返回 0");
        Thread.Sleep(260);
        var rate = meter.Observe(110, 2000, 1);
        Check(rate.PacketsPerSecond > 100 && rate.PacketsPerSecond < 1000,
            $"pps 应在合理区间，实际 {rate.PacketsPerSecond:F1}");
        Check(rate.LostPerSecond > 0, "丢包速率应 > 0");
    }

    private static void SameSubnet()
    {
        Check(NicCatalog.SameSubnet(IPAddress.Parse("192.168.1.10"), 24, IPAddress.Parse("192.168.1.20")), "/24 同段");
        Check(!NicCatalog.SameSubnet(IPAddress.Parse("192.168.1.10"), 24, IPAddress.Parse("192.168.2.20")), "/24 跨段");
        Check(NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 8, IPAddress.Parse("10.255.255.255")), "/8 同段");
        // 回归：USB 网卡报 PrefixLength=0 时，同 /24 目标不得被误判为跨段
        Check(NicCatalog.SameSubnet(IPAddress.Parse("192.168.100.102"), 0, IPAddress.Parse("192.168.100.111")),
            "前缀 0 降级 /24 同段（误报回归）");
        Check(NicCatalog.SameSubnet(IPAddress.Parse("192.168.100.102"), 33, IPAddress.Parse("192.168.100.111")),
            "前缀 33 降级 /24 同段（误报回归）");
        Check(!NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 0, IPAddress.Parse("10.1.1.2")),
            "前缀 0 降级 /24 后仍应区分跨段");
    }

    private static void IsLocalAddress()
    {
        var nics = new[]
        {
            new Core.Models.NicAddress { Address = IPAddress.Parse("192.168.1.10"), PrefixLength = 24 },
            new Core.Models.NicAddress { Address = IPAddress.Parse("172.16.0.5"), PrefixLength = 16 }
        };
        // 回归：同网段的远端目标机不得被误判为本机地址（原 SameSubnet 语义会误判）
        Check(!NicCatalog.IsLocalAddress(IPAddress.Parse("192.168.1.99"), nics), "同网段远端 IP 不算本机地址");
        Check(NicCatalog.IsLocalAddress(IPAddress.Parse("192.168.1.10"), nics), "本机网卡 IP 应判为本机地址");
        Check(NicCatalog.IsLocalAddress(IPAddress.Loopback, nics), "回环地址应判为本机地址");
        Check(!NicCatalog.IsLocalAddress(IPAddress.Parse("8.8.8.8"), nics), "公网地址非本机");
    }

    private static void NicAddressDisplayText()
    {
        var any = new Core.Models.NicAddress
        {
            Name = "所有网卡", Ip = "0.0.0.0", Address = IPAddress.Any, StatusText = "先用这个测通"
        };
        Check(any.ComboText.Contains("所有网卡") && any.ComboText.Contains("0.0.0.0"), "ComboText 含名称与 IP");
        Check(any.ToString() == any.ComboText, "ToString 兜底返回 ComboText（防止下拉项显示类型名）");
        Check(!any.ToString().Contains("NicAddress"), "显示文本不得是类型名");
    }

    private static void ReportFormats()
    {
        var data = new ReportData("TEST-PC", DateTimeOffset.Parse("2026-12-02T19:00:00+08:00"),
            "开始: 19:00:00 累计发送: 100 包", "实收: 99 缺口: 1");
        var text = ReportExporter.ToText(data);
        Check(text.Contains("电脑: TEST-PC") && text.Contains("--- 发送 ---"), "文本格式");
        var json = ReportExporter.ToJson(data);
        Check(json.Contains("\"MachineName\"") && json.Contains("TEST-PC"), "JSON 格式");
        var csv = ReportExporter.ToCsv(data);
        Check(csv.StartsWith("section,key,value") && csv.Contains("send,"), "CSV 格式");
    }

    // ===== 安全审查补齐：失败路径 / 边界 / 注入场景 =====

    private static void HeaderSizeNotValidated()
    {
        var buffer = new byte[64];
        ProbePacket.Write(buffer, 1, 1, 0, 0);
        buffer[6] = 99; // 声明 headerSize=99，实际仍为 40 字节头
        Check(ProbePacket.TryRead(buffer, out _), "当前实现不校验 headerSize 字段，畸形头被接受");
    }

    private static void ReservedNotValidated()
    {
        var buffer = new byte[64];
        ProbePacket.Write(buffer, 1, 1, 0, 0);
        buffer[12] = 0xFF; // 声明保留字段非 0
        buffer[38] = 0xFF;
        Check(ProbePacket.TryRead(buffer, out _), "当前实现不校验保留字段，伪造头被接受");
    }

    private static void PayloadSizeNotValidated()
    {
        var buffer = new byte[64];
        ProbePacket.Write(buffer, 1, 1, 0, 0);
        buffer[32] = 0; // 声明 payloadSize=0，与实际收到的 64 字节不符
        Check(ProbePacket.TryRead(buffer.AsSpan(0, 64), out var h), "当前实现不校验 payloadSize 与包长一致性");
        Check(h.PayloadSize == 0, "畸形 payloadSize 应被原样读出");
    }

    private static void OversizeSafe()
    {
        Check(!ProbePacket.TryRead(new byte[39], out _), "短包拒绝");
        var huge = new byte[200_000];
        ProbePacket.Write(huge, 1, 1, 0, 0);
        Check(ProbePacket.TryRead(huge, out var h), "大包不越界");
        Check(h.PayloadSize == huge.Length, "大包 payloadSize 正确");
    }

    private static void SessionHijackResetsStats()
    {
        var tracker = new SequenceTracker();
        tracker.Observe(100, 1);
        tracker.Observe(100, 2);
        tracker.Observe(100, 3);
        Check(tracker.GetSnapshot().Received == 3, "首个 session 应有 3 包");
        // 任意来源伪造一个不同 sessionId 的包即可清零统计
        Check(tracker.Observe(999, 1), "换 sessionId 应重置");
        var s = tracker.GetSnapshot();
        Check(s.Received == 1 && s.Lost == 0 && s.SessionId == 999, "统计被任意 sessionId 清零（现状）");
    }

    private static void SequenceZeroBoundary()
    {
        var tracker = new SequenceTracker();
        Check(tracker.Observe(1, 0), "序号 0 应可作为首包");
        Check(!tracker.Observe(1, 0), "序号 0 重复应算乱序");
        var s = tracker.GetSnapshot();
        Check(s.OutOfOrder == 1 && s.Lost == 0, "序号 0 不应导致无符号下溢");
    }

    private static void SameSubnetBoundaries()
    {
        Check(NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 32, IPAddress.Parse("10.0.0.1")), "/32 同地址");
        Check(!NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 32, IPAddress.Parse("10.0.0.2")), "/32 不同地址");
        Check(NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 31, IPAddress.Parse("10.0.0.0")), "/31 同段");
        Check(!NicCatalog.SameSubnet(IPAddress.Parse("10.0.0.1"), 31, IPAddress.Parse("10.0.0.2")), "/31 跨段");
        // IPv6 不支持，必须明确返回 false 而不是误判
        Check(!NicCatalog.SameSubnet(IPAddress.IPv6Loopback, 64, IPAddress.IPv6Loopback), "IPv6 应明确拒绝");
    }

    private static void CsvFormulaStatus()
    {
        var data = new ReportData("=cmd|'/c calc'!A1", DateTimeOffset.UnixEpoch, "=HYPERLINK(\"x\")", "+SUM(1,1)");
        var csv = ReportExporter.ToCsv(data);
        Check(csv.Contains("=cmd"), "CSV 未对公式注入做转义（现状记录，P3）");
    }

    private static void ForeignPacketIntegration()
    {
        using var probe = new System.Net.Sockets.UdpClient(0);
        int port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();

        var receiver = new UdpReceiveWorker();
        try
        {
            receiver.Start(new ReceiveConfig { LocalAddress = IPAddress.Loopback, Port = port });
            using var attacker = new System.Net.Sockets.UdpClient();
            // 未授权注入：无 magic 的随机包
            attacker.Send(new byte[] { 1, 2, 3 }, 3, "127.0.0.1", port);
            Thread.Sleep(150);
            var snap = receiver.Snapshot();
            Check(snap.Foreign >= 1, $"非本工具包应计入 Foreign，实际 {snap.Foreign}");
            Check(snap.Received == 0, $"非本工具包不应计入 Received，实际 {snap.Received}");
        }
        finally { receiver.Stop(); }
    }

    private static void TcpRefusedRecordsError()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop(); // 确保端口无监听

        var client = new TcpWorker();
        try
        {
            client.Start(new TcpConfig
            {
                IsClient = true,
                LocalAddress = IPAddress.Loopback,
                Remote = new IPEndPoint(IPAddress.Loopback, port),
                PayloadSize = 64, IntervalMs = 1, Burst = 1, DurationSeconds = 1
            });
            Thread.Sleep(3600);
            var snap = client.Snapshot();
            Check(snap.Errors > 0, $"连接被拒应记录错误，实际 Errors={snap.Errors}, Running={snap.Running}, LastError=[{snap.LastError}]");
            Check(!string.IsNullOrEmpty(snap.LastError), "LastError 应非空");
        }
        finally { client.Stop(); }
    }

    private static void TcpPortInUseFails()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var server = new TcpWorker();
        try
        {
            bool threw = false;
            try
            {
                server.Start(new TcpConfig { IsClient = false, LocalAddress = IPAddress.Loopback, Port = port });
            }
            catch (System.Net.Sockets.SocketException) { threw = true; }
            Check(threw, "端口占用时服务端绑定应快速失败");
        }
        finally { server.Stop(); }
    }

    private static void StopIdempotent()
    {
        var sender = new UdpSendWorker();
        var receiver = new UdpReceiveWorker();
        var tcp = new TcpWorker();
        // 未 Start 直接 Stop 不应抛异常
        sender.Stop();
        receiver.Stop();
        tcp.Stop();
        // Start 后连续 Stop
        using var probe = new System.Net.Sockets.UdpClient(0);
        int idlePort = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();
        receiver.Start(new ReceiveConfig { LocalAddress = IPAddress.Loopback, Port = idlePort });
        receiver.Stop();
        receiver.Stop();
        Check(!receiver.IsRunning, "Stop 后 IsRunning 应为 false");
    }

    private static void ConfigRejectsInvalid()
    {
        // 这些参数若进入工作线程，会在未捕获异常处终止进程；必须在 Start 入口拒绝。
        var badSend = new[]
        {
            new SendConfig { PayloadSize = 0 },
            new SendConfig { PayloadSize = 39 },
            new SendConfig { PayloadSize = 65001 },
            new SendConfig { IntervalMs = 0 },
            new SendConfig { IntervalMs = 60001 },
            new SendConfig { Burst = 0 },
            new SendConfig { Burst = 10001 },
            new SendConfig { DurationSeconds = -1 }
        };
        foreach (var cfg in badSend)
        {
            var worker = new UdpSendWorker();
            bool rejected = false;
            try { worker.Start(cfg); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected, $"非法 SendConfig 应被拒绝：size={cfg.PayloadSize}, interval={cfg.IntervalMs}, burst={cfg.Burst}");
            Check(!worker.IsRunning, "被拒后 worker 不应运行");
        }

        var badRecv = new UdpReceiveWorker();
        bool recvRejected = false;
        try { badRecv.Start(new ReceiveConfig { Port = 0 }); }
        catch (ArgumentOutOfRangeException) { recvRejected = true; }
        Check(recvRejected, "端口 0 必须在 Core 层拒绝");
        Check(!badRecv.IsRunning, "被拒后接收 worker 不应运行");

        var badTcp = new TcpWorker();
        bool tcpRejected = false;
        try
        {
            badTcp.Start(new TcpConfig
            {
                IsClient = true,
                LocalAddress = IPAddress.Loopback,
                Remote = new IPEndPoint(IPAddress.Loopback, 19002),
                PayloadSize = 7
            });
        }
        catch (ArgumentOutOfRangeException) { tcpRejected = true; }
        Check(tcpRejected, "非法 TCP PayloadSize 必须在 Core 层拒绝");
        Check(!badTcp.IsRunning, "被拒后 TCP worker 不应运行");
    }

    private static void ConfigAcceptsValid()
    {
        using var probe = new System.Net.Sockets.UdpClient(0);
        int port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();

        var receiver = new UdpReceiveWorker();
        try
        {
            receiver.Start(new ReceiveConfig { LocalAddress = IPAddress.Loopback, Port = port });
            Check(receiver.IsRunning, "合法 ReceiveConfig 应启动");
        }
        finally { receiver.Stop(); }

        var sender = new UdpSendWorker();
        try
        {
            sender.Start(new SendConfig
            {
                LocalAddress = IPAddress.Loopback,
                Remote = new IPEndPoint(IPAddress.Loopback, port),
                PayloadSize = 1200, IntervalMs = 1, Burst = 1, DurationSeconds = 1
            });
            Check(sender.IsRunning, "合法 SendConfig 应启动");
        }
        finally { sender.Stop(); }
    }
}
