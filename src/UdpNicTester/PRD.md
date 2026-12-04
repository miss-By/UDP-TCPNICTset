# 产品需求文档（PRD）— UdpNicTester 源码复刻

## 1. 文档信息

| 字段 | 内容 |
|------|------|
| 标题 | UdpNicTester 源码复刻（协议 1:1 + 内部工程改进） |
| 作者 | WorkBuddy（吴八哥专家会话） |
| 日期 | 2026-12-02 |
| 版本 | v1.0.0 |
| 状态 | 已确认（grill-me 决策收敛） |

## 2. 背景与问题

- 业务背景：`E:/udp测试工具` 下只有已编译产物（`UdpNicTester.exe` / `.dll` / `.pdb`），无源码，无法维护、审计或扩展。
- 当前痛点：工具行为已通过静态分析还原（fnd_4–fnd_9，40 字节私有头、绝对时刻调度、序号追踪、1 秒滑窗统计），但缺少可编译、可测试的实现。
- 不做会怎样：每次改动只能改二进制，无法回归验证；协议细节只存在于 IL 中，知识不可传承。

## 3. 目标

- 业务目标：交付一套可编译、可测试、可打包的 C# 源码，行为与协议与原程序互通。
- 用户目标：能用新源码构建出的程序与原 `UdpNicTester.exe` 互发互通，并能在源码上做后续修改。

## 4. 目标用户

| 用户角色 | 场景 | 核心痛点 |
|----------|------|----------|
| 网络/嵌入式工程师 | 双机之间验证网卡吞吐与丢包 | 需要确认工具是否真的走了物理网卡，而不是本机协议栈回环 |
| 维护者 | 在既有工具上加功能 | 无源码，无法修改与回归测试 |

## 5. 范围

### 5.1 范围内

- `net8.0` WPF 桌面应用，完整 GUI（网卡列表、发送面板、接收面板、日志、统计、报告复制）。
- 协议 1:1：`magic=0x54504455`（线上字节 "UDPT"）、version=1、headerSize=40、40 字节小端头 + `0x5A` 载荷填充。
- 行为 1:1：绝对时刻调度、burst、winmm 1ms 定时、`SIO_UDP_CONNRESET`、序号缺口/乱序统计、1 秒滑窗速率。
- 分层：`UdpNicTester.Core`（无 WPF 依赖）+ `UdpNicTester`（WPF）+ `UdpNicTester.Tests`（零外部依赖断言式单元测试）。
- 改进：报告导出 CSV/JSON、构建脚本、暗色主题。
- PRD、README、构建脚本、测试清单。

### 5.2 范围外

- 不修改原二进制与目录中的任何既有文件。
- 不解析/复刻 XAML 编译后的 BAML 控件初值（实测不可读）；输入框初值按“假设值”给出并在 README 标注。
- 不做像素级 UI 还原（已确认允许暗色主题）。
- 不做安装器、签名、自动更新。

## 6. 用户故事

1. 作为网络工程师，我希望选一块网卡并向对端 IP/端口持续发包，以便测量该网卡的实际吞吐。
2. 作为网络工程师，我希望在另一台机器监听端口并看到实收、缺口、丢包率、乱序和吞吐，以便判断网卡/链路质量。
3. 作为维护者，我希望核心协议有单元测试，以便改代码后快速回归。
4. 作为使用者，我希望把结果导出为 CSV/JSON，以便粘贴到报告或做进一步分析。

## 7. 功能需求

### FR-01 探测包编解码（P0）

- 描述：40 字节小端头，`Write` 写满 40 字节并把 40 字节之后填充 `0x5A`；`TryRead` 校验长度 ≥40、magic、version。
- 验收标准：
  - Given 任意 session/sequence/burstIndex，When `ProbePacket.Write` 后 `TryRead`，Then 字段逐一相等。
  - Given 长度 <40 或 magic 不符或 version≠1，When `TryRead`，Then 返回 false。
  - Given 载荷长度 >40，When `Write`，Then 偏移 40 起全部为 `0x5A`。

### FR-02 序号追踪（P0）

- 描述：按 sessionId 分组；首次包建立会话；序号大于最高值时累加 `lost += seq-highest-1`，否则累加 `outOfOrder`。
- 验收标准：
  - Given 新 session 首包序号 100，When Observe，Then `received=1, highest=100, lost=0`。
  - Given 已有 highest=100，When Observe(101)，Then `lost=0`；Observe(105) 后 `lost=4`。
  - Given Observe(99) 或重复 Observe(100)，Then `outOfOrder++` 且 `received` 不变。

### FR-03 吞吐计量（P0）

- 描述：1 秒滑动窗口；`ppsΔ/s`、`bytesΔ*8/1e6/s`、`lostΔ/s`；窗口 <0.2 秒返回全 0。
- 验收标准：Given 两个相隔 1 秒的样本 (100,1000,0) 与 (200,2000,1)，When Observe 第二个，Then pps≈100、Mbps≈0.008、lost≈1。

### FR-04 UDP 发送引擎（P0）

- 描述：绑定所选网卡 IP:0，8 MiB 发送缓冲；`Random.Shared.Next(1,int.MaxValue)` 作 sessionId；绝对时刻调度、burst、duration=0 无限；`winmm.timeBeginPeriod(1)` / `End1Ms` 配对。
- 验收标准：
  - Given 参数 size=1400/interval=1ms/burst=1/duration=1s，When 启动并结束，Then 收到包序列连续、magic/version 正确、`ScheduleSlips` 可见。
  - Given 目标不可达，When 发送抛 SocketException，Then `Errors>0` 且 `LastError` 非空。

### FR-05 UDP 接收引擎（P0）

- 描述：绑定 LocalAddress:Port；`SO_REUSEADDR`、16 MiB 缓冲、`SIO_UDP_CONNRESET`；64 KiB `ReceiveFrom` 循环；非法包计 `Foreign`。
- 验收标准：
  - Given 对端按 FR-01 发包，When 接收端运行，Then `Received` 与发送数一致（同机回环或直连）。
  - Given 发送一个 10 字节随机 UDP 包，When 接收，Then `Foreign++` 且 `Received` 不变。

### FR-06 网卡目录（P0）

- 描述：枚举非 Loopback 的 IPv4 单播地址，按“已连接优先 + 名称 OrdinalIgnoreCase”排序；提供 `SameSubnet` 与 `IsLocalAddress`。
- 验收标准：Given 掩码 /24 与同段/跨段地址，When SameSubnet，Then 分别返回 true/false；本地回环地址不出现在目录。

### FR-07 GUI 与参数校验（P0）

- 描述：左侧网卡列表 + “用作发送端/接收端”；发送面板（网卡、目标 IP、端口、包大小、周期、每周期包数、时长、预设按钮）；接收面板（网卡、监听端口）；250 ms 刷新；日志框；报告复制。
- 参数范围：size 40–65000、interval 0.2–60000 ms、burst 1–10000、duration ≥0（0=无限）。
- 验收标准：
  - Given 越界参数，When 点“开始发送”，Then 弹出对应提示且不启动。
  - Given size>1472，When 参数变化，Then 理论速率标签显示“会 IP 分片”。
  - Given 目标是本机地址，When 启动发送，Then 弹出“不经过物理网卡”确认。
  - Given 目标与所选网卡不同网段，When 启动发送，Then 弹出改用同网段网卡的建议。

### FR-08 报告导出（P1，改进）

- 描述：保留原“复制报告”按钮与文本格式；新增“导出 CSV”“导出 JSON”。
- 验收标准：Given 有过一次收发，When 导出，Then 生成含时间戳、参数、统计字段的文件。

### FR-09 构建脚本与自检（P1，改进）

- 描述：`build.ps1` 一键 `dotnet build` + `dotnet test`（自检）+ `dotnet publish`；输出 SHA256。
- 验收标准：在装有 .NET 8 SDK/运行时的 Windows 上执行脚本，Then 编译、自检、发布全部成功。

### FR-10 暗色主题（P2，改进）

- 描述：保留原布局与控件，提供主题切换按钮；不改动协议与统计。
- 验收标准：切换后所有文本/背景对比可读，统计颜色（异常红色）仍生效。

## 8. 非功能需求

| 类型 | 要求 |
|------|------|
| 性能 | 5000 pps 目标下 UI 不卡（统计 250 ms 聚合刷新，不在 UI 线程做 socket I/O） |
| 兼容性 | `net8.0-windows`，依赖 `Microsoft.WindowsDesktop.App 8.0.7`（已验证存在） |
| 可维护性 | Core 不引用 WPF；测试项目零 NuGet 依赖，离线可跑 |
| 保真 | 协议字节 1:1；对外行为与原 exe 互通；UI 外观允许偏离 |

## 9. 交互与体验

### 9.1 主流程

1. 启动 → 自动枚举网卡 → 日志“就绪。接收端先点开始接收，发送端再开始。两台电脑的端口要一致。”
2. 接收端选网卡 + 端口 → 开始接收。
3. 发送端选网卡 + 目标 IP/端口 + 参数 → 开始发送。
4. 双方 250 ms 刷新统计；结束后日志汇总；可复制/导出报告。

### 9.2 关键页面

| 页面 | 元素 | 说明 |
|------|------|------|
| 主窗口 | 网卡 ListBox | 显示名称/描述/IP/速率/状态；“所有网卡(0.0.0.0)”为伪选项 |
| 发送区 | 各参数 TextBox + 预设按钮 | 1500B 预设 0.667ms；1ms 预设 interval=1/burst=1/size=1400 |
| 接收区 | 监听端口 TextBox | 支持“所有网卡”与指定 IP 绑定 |
| 统计区 | 发送/接收 TextBlock | pps、Mbps、累计、失败/缺口、乱序、最近来源 |
| 底部 | LogBox + 报告按钮 | 带时间戳日志；复制/CSV/JSON/主题切换 |

### 9.3 异常与空状态

| 场景 | 表现 |
|------|------|
| 无网卡 | 列表为空，日志提示刷新；发送/接收按钮不可用 |
| 端口被占用 | MessageBox“接收端绑定失败：…\n端口可能已被占用，或需要允许防火墙。” |
| 目标 IP 无效 | MessageBox“目标 IP 无效。” |
| 尚未收发 | 报告显示“还没有开始过发送或接收。” |

## 10. 数据需求

- 采集：sessionId、sequence、timestamp、payloadSize、burstIndex、源地址、包长、序号缺口、乱序/重复、非本工具包。
- 校验：见 FR-01 / FR-07。
- 保留：仅内存，不落盘；报告按需导出。

## 11. 风险与待确认问题

| 风险/问题 | 影响 | 缓解方案 |
|-----------|------|----------|
| BAML 控件初值不可读 | 初始界面数值可能与原版不同 | README 标注为假设值，不影响协议与行为 |
| UI 外观现代化 | 像素级对照失效 | 已确认接受；以协议互通与行为对照为验证基准 |
| winmm 1ms 定时在部分系统无效 | 调度精度下降 | `ScheduleSlips` 指标可见，不影响功能 |
| 原程序 `payloadSize` 字段写入的是整包长度（含 40 字节头） | 解码需一致 | 按 IL 原样实现并由单测覆盖 |

## 12. 发布标准

- [ ] Core 单元测试全部通过
- [ ] `dotnet build` 零错误
- [ ] `dotnet publish` 产出 exe
- [ ] 协议字段与 fnd_5 逐项对照一致
- [ ] README 标注假设值与已知差异

## 13. 附录

- 证据：`ANALYSIS-REPORT.md`（fnd_4–fnd_9，ev_46b2 / ev_1fa9 / ev_c724 / ev_b50e / ev_74a4 / ev_b42c）
- 原程序：`E:/udp测试工具/UdpNicTester.exe`（未改动）
