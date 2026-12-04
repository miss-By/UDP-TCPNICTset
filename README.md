# 网络 TCP/UDP 丢包测试程序（UDP-TCPNICTset）

基于对原版 `UdpNicTester` 的静态分析与双进程互发实测复刻的 WPF 诊断工具。提供 **UDP 丢包测试** 与 **TCP 吞吐测试** 两种模式，协议与统计行为对原版保持 1:1，并附带单文件绿色启动器。

## 功能

- **UDP 模式**：指定网卡发包、序号缺口/乱序/重复统计、丢包率、实时速率日志、多网卡接收（"所有网卡"绑定 `0.0.0.0`）
- **TCP 模式**：客户端/服务端吞吐测试
- **5 套主题**：Light / Dark / Ocean / Forest / Amber
- **单文件绿色版**：`UdpNicTesterGreen.exe` 内嵌 .NET 8 运行时安装包与主程序，首次运行检测运行时，缺失则静默安装

## 目录结构

```
.
├── src/UdpNicTester/
│   ├── App/                       # WPF 界面（MainWindow + TcpPanel + 5 套主题）
│   ├── Core/                      # 协议与引擎，无 WPF 依赖
│   │   ├── Models/                # NicAddress
│   │   ├── Services/              # Udp/Tcp Worker、SequenceTracker、ThroughputMeter、NicCatalog、ConfigValidator 等
│   │   └── Export/ReportExporter.cs
│   ├── Bootstrapper/              # net48 单文件绿色启动器（内嵌运行时安装包）
│   ├── Tests/                     # 零 NuGet 依赖自检（30 项）
│   ├── Tools/                     # UdpBench / UiaProbe 辅助工具
│   ├── UdpNicTester.slnx
│   └── build.ps1                  # 一键自检 + 编译 + 发布
├── ANALYSIS-REPORT.md             # 原版静态分析
├── INTEROP-TEST-REPORT.md         # 双进程互发实测报告（在 src/UdpNicTester/）
├── SECURITY-REVIEW.md             # 权限/安全审查
└── LOSS-ANALYSIS-*.md             # 丢包归因实测记录
```

## 构建

要求：Windows + .NET 8 SDK（SDK 10.x 亦可编译 net8.0 目标）。

```powershell
# 编译主程序并发布到 src/UdpNicTester/publish
dotnet publish src/UdpNicTester/App/UdpNicTester.csproj -c Release -o src/UdpNicTester/publish

# 编译单文件绿色版（内嵌 Bootstrapper/Resources/runtime-installer.exe）
dotnet build src/UdpNicTester/Bootstrapper/Bootstrapper.csproj -c Release
```

> 绿色版构建依赖 `src/UdpNicTester/Bootstrapper/Resources/runtime-installer.exe`（windowsdesktop-runtime-8.0.34-win-x64）。该文件已随仓库提供；若需更换版本，替换同名文件即可。

## 自检

```bash
dotnet run --project src/UdpNicTester/Tests/UdpNicTester.Tests.csproj -c Release
```

当前 **30/30 通过**，含真实 socket 回环、`0.0.0.0` 多网卡收包、TCP 握手、非法配置拒绝等场景。

## 协议

40 字节小端私有头，magic `0x54504455`（线上字节 "UDPT"），version=1，headerSize=40；
字段：sessionId / sequence / timestamp / payloadSize（整包长度）/ burstIndex；40 字节之后填充 `0x5A`。
接收端校验长度 ≥40、magic、version，否则计入"非本工具包"。

## 说明

- 物理 exe 名为 `UdpNicTester.exe`（Windows 文件名不能含 `/`），界面显示名为「网络TCP/UDP丢包测试程序」。
- 普通 UDP 工具发的包不计入"累计实收"，只计入"非本工具包"——本工具只识别自己的私有头。
- UDP 无连接：`SendTo` 成功仅表示内核已接受，不代表对端应用收到；对端防火墙会拦截入站包。
