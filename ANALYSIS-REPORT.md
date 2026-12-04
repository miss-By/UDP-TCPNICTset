# UdpNicTester 静态分析报告

分析时间：2026-12-02 · 方式：静态分析（未运行目标）
目标：`E:/udp测试工具/UdpNicTester.dll`（配套 `.exe` / `.pdb` / `.runtimeconfig.json`）
SHA256：`f2ae53e9cbb95c9f6742f004f4b6708ba0af848d27f4d54436153d4a5f728037`
ILSpy 引擎未安装，结论来自 .NET 元数据 + IL 解码（非 C# 反编译）。

## 1. 它是什么

一个 .NET 8 WPF 桌面程序（`Microsoft.WindowsDesktop.App`，AnyCPU），用于**双机 UDP 网卡吞吐/丢包测试**：接收端先监听端口，发送端按指定网卡、目标 IP/端口、包大小、周期、每周期包数和时长打流；接收端统计实收、序号缺口、丢包率、乱序/重复、吞吐与最近来源。程序含 30 个类型、297 个方法，无网络依赖，唯一 P/Invoke 是 `winmm.dll!timeBeginPeriod/timeEndPeriod(1)`。
证据：`ev_a2f5…`, `ev_b6f4…`, `ev_49ed…`, `ev_b42c…`（finding `fnd_4`）

## 2. 私有探测头（40 字节，小端）

| 偏移 | 类型 | 含义 |
|---|---|---|
| 0 | uint32 | magic = `0x54504455`（"TPDU"大端写法） |
| 4 | uint16 | version = 1 |
| 6 | uint16 | headerSize = 40 |
| 8 | uint32 | sessionId（发送启动时随机） |
| 12 | uint32 | 保留 = 0 |
| 16 | uint64 | sequence（从 1 递增） |
| 24 | int64 | timestamp（Stopwatch 时间戳） |
| 32 | int32 | payloadSize（整包长度） |
| 36 | uint16 | burstIndex |
| 38 | uint16 | 保留 = 0 |
| 40+ | byte | 载荷填充 `0x5A` |

`TryRead` 要求包长 ≥ 40、magic 与 version 匹配，否则计入“非本工具包”。
证据：`ev_46b2…`（finding `fnd_5`）

## 3. 发送端

- UDP socket 绑定所选网卡 IP:0，发送缓冲 8 MiB，后台高优先级线程 `udp-send`。
- sessionId = `Random.Shared.Next(1, int.MaxValue)`；每周期 burst 个包，按 `Stopwatch` 绝对时刻调度，序号从 1 递增。
- 落后超过 2 个周期记 `scheduleSlips` 并重置基准；等待 >15 ms → `Sleep(10)`，>2 ms → `Sleep(1)`，否则 `SpinWait(40)`。
- `SendTo` 异常记入 `lastError` 并累计 `errors`；duration=0 表示持续发送直到手动停止；退出时停止 Stopwatch 并 `timeEndPeriod(1)`。
证据：`ev_1fa9…`, `ev_b42c…`（finding `fnd_6`）

## 4. 接收端

- 绑定 LocalAddress:Port，设置 `SO_REUSEADDR`、16 MiB 接收缓冲，`IOControl(SIO_UDP_CONNRESET=-1744830452)` 防止 ICMP 端口不可达中断接收。
- 64 KiB 缓冲循环 `ReceiveFrom`；包头校验失败计入 foreign，成功则按 sessionId/sequence 送入 `SequenceTracker`。
- `SequenceTracker`：新 session 重置 highest；sequence > highest 时 `lost += sequence-highest-1`；≤ highest 记 `outOfOrder`（重复/乱序）。
- `ThroughputMeter` 维护 1 秒滑动窗口，输出 pps、Mbps（bytes×8/1e6）和丢包速率。
证据：`ev_c724…`（finding `fnd_7`）

## 5. 网卡与交互

- `NicCatalog.List()` 遍历 `NetworkInterface.GetAllNetworkInterfaces()`，取非 Loopback 的 IPv4 单播地址，含名称/描述/IP/速率/状态/前缀长度，按“已连接优先、名称 OrdinalIgnoreCase”排序；提供 `SameSubnet`、`IsLocalAddress` 辅助判断。
- “所有网卡 / 0.0.0.0”为伪选项，用于先做基础连通性测试。
- 参数校验：包大小 40–65000 字节、周期 0.2–60000 ms（1500 Hz 预设 0.667）、每周期 1–10000 包、时长 ≥0（0=无限）。
- 提示：>1472 字节会 IP 分片；目标是本机 IP 时数据走协议栈内部、不经过物理网卡，不能用于判断网卡丢包；目标与发送网卡不同网段时建议换卡。
- UI 每 250 ms 刷新统计；可复制带时间戳的完整报告文本。
证据：`ev_b50e…`, `ev_74a4…`, `ev_49ed…`（findings `fnd_8`, `fnd_9`）

## 6. 已知边界

- 未运行程序，未做运行时行为验证；控件初值编译在 BAML 中，本次未解析。
- 调查记忆中 `fnd_1`–`fnd_3` 属上一轮 iVentoy 相关任务，与本目标无关。
