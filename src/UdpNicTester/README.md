# UdpNicTester 源码复刻

基于 `E:/udp测试工具/UdpNicTester.dll` 的静态分析证据（fnd_4–fnd_9）复刻的 C# 源码。

## 目录结构

```
UdpNicTester/
├── PRD.md                     # 产品需求文档（grill-me 决策已收敛）
├── build.ps1                  # 一键自检 + 编译 + 发布
├── Core/                      # 协议与引擎，无 WPF 依赖
│   ├── Models/NicAddress.cs
│   ├── Services/ProbePacket.cs       # 40 字节小端头 + 0x5A 填充
│   ├── Services/SequenceTracker.cs   # 序号缺口/乱序
│   ├── Services/ThroughputMeter.cs   # 1 秒滑动窗口
│   ├── Services/NicCatalog.cs        # 网卡枚举/同网段判断
│   ├── Services/UdpSendWorker.cs     # 绝对时刻调度发送
│   ├── Services/UdpReceiveWorker.cs  # SIO_UDP_CONNRESET 接收
│   ├── Services/WinmmTimer.cs        # 1ms 定时
│   └── Export/ReportExporter.cs      # 文本/CSV/JSON 报告
├── App/                       # WPF 界面
│   ├── MainWindow.xaml / .cs
│   └── Themes/Light.xaml, Dark.xaml
└── Tests/                     # 零 NuGet 依赖自检（13 项含 UDP 回环）
```

## 构建与运行

要求：Windows + .NET 8 SDK（已验证 SDK 10.0.301 可编译 net8.0 目标；运行时 `Microsoft.WindowsDesktop.App 8.0.7` 已安装）。

```powershell
powershell -ExecutionPolicy Bypass -File E:\udp测试工具\src\UdpNicTester\build.ps1
```

产物：`publish/UdpNicTester.exe`，日志 `build-*.log`（含 SHA256）。

仅跑自检：

```bash
cd E:/udp测试工具/src/UdpNicTester
dotnet run --project Tests/UdpNicTester.Tests.csproj -c Release
```

## 协议（与原程序 1:1）

40 字节小端头，magic `0x54504455`（线上字节 "UDPT"），version=1，headerSize=40；
字段：sessionId / sequence / timestamp / payloadSize（整包长度）/ burstIndex；
40 字节之后填充 `0x5A`。接收端校验长度 ≥40、magic、version，否则计入“非本工具包”。

## 已知差异与假设

| 项 | 说明 |
|---|---|
| 输入框初值 | 双进程实测时用 UIA 读取原始 exe 真实初值并已对齐：size 1200、interval 0.667、burst 100、duration 10、端口 19001 |
| UI 外观 | 已确认允许暗色主题，像素级外观不再 1:1；协议与统计行为 1:1 |
| 改进项 | 代码分层 + 13 项自检 + CSV/JSON 导出 + 构建脚本 + 暗色主题（用户确认） |
| 互发实测 | **已完成**：复刻→原始 121,200 包、原始→复刻 36,100 包，双向包数与最高序号精确一致，详见 `INTEROP-TEST-REPORT.md` |
| 水位线语义 | 乱序到达的晚包不回补 `lost` 缺口——这是原程序行为，已 1:1 保留并由并发测试覆盖 |

## 验证状态

- Core 自检：13/13 通过（含真实 UDP 回环发包→收包）
- WPF 编译：0 警告 / 0 错误
- **双进程互发实测**：3 个场景（双向 + 修正后回归）全部通过，包数/序号/丢包率逐项一致
- 产物：见 `publish/` 与 `build-*.log`
- 实测报告：`INTEROP-TEST-REPORT.md`（含实时日志片段、一致项/差异项/失败点汇总）
