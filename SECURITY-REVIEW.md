# 安全与权限审查报告 — 网络TCP/UDP丢包测试程序

日期：2026-12-04
审查对象：`E:\udp测试工具\src\UdpNicTester`（全部 Core / App / Tests 源码，逐文件实读）
审查方式：源码静态审查 + 真实 socket 集成测试 + 回归自检（28 项）
结论先行：**本项目不存在用户/角色/令牌/授权判定等权限实现，传统意义的「未授权访问 / 水平越权 / 垂直越权」无对应攻击面。真正的高风险在协议完整性与配置边界校验，已修复一处、记录三处待决。**

---

## 1. 需求目标、权限模型与角色边界

### 1.1 需求目标（来自 `PRD.md` §2–§5）
- 交付可编译、可测试、可打包的 C# 源码，与已编译的 `UdpNicTester.exe` 协议互通（40 字节私有头，magic `0x54504455`）。
- 网络工程师用双机验证网卡吞吐与丢包；维护者在源码上继续修改。
- 范围明确排除：安装器、签名、自动更新、安装到系统目录、持久化数据。

### 1.2 权限模型：N/A（事实认定）
逐文件搜索 `permission|authoriz|authentication|role|claim|token|session(登录)|login|password|credential|principal|acl|isadmin|privilege` 的结果：
- 唯一命中是 `sessionId`——UDP 探测头的**序号会话标识**（`ProbePacket.cs:8`、`SequenceTracker.cs:8`），不是身份认证会话。
- 无 `App.xaml.cs` 启动鉴权、无用户表、无配置文件凭证、无管理员权限检查。

**结论**：这是单机、单用户、无服务端的诊断工具。没有"主体—客体—权限"三元组，因此：
| 审查项 | 结论 | 依据 |
|---|---|---|
| 未授权访问（认证绕过） | 不适用 | 无登录入口、无会话、无服务端 |
| 水平越权 | 不适用 | 无多用户、无资源归属 |
| 垂直越权 | 不适用 | 无角色、无权限分级 |
| 最小权限 | 部分适用 | 仅涉及进程权限与网络绑定范围（见 §2.5） |
| 敏感数据保护 | 适用 | 报告导出含机器名、IP、拓扑（见 §2.6） |

> 若后续要给本工具加"受控运行/只允许特定网卡发包"之类约束，属于**新增需求**，不是修复现有权限缺陷。见 §1.5 待确认问题。

### 1.3 角色边界（实际存在的边界）
| 边界 | 实现位置 | 强度 |
|---|---|---|
| UI 参数校验 | `MainWindow.TryReadSendParams` / `TcpPanel.TryReadParams` | 有范围检查，但仅 UI 层 |
| Core 库调用 | `UdpSendWorker.Start` / `UdpReceiveWorker.Start` / `TcpWorker.Start` | **审查前仅有 null 检查** → 已补 `ConfigValidator`（见 §4） |
| 网卡/网段边界 | `NicCatalog.SameSubnet` / `IsLocalAddress` | 仅提示不拦截，用户可继续 |
| 网络监听边界 | `ReceiveConfig.LocalAddress` 默认 `IPAddress.Any` | 绑定所有网卡，无来源白名单 |

### 1.4 验收标准（来自 PRD FR-01~FR-10 + §12）
- 协议字节 1:1；`magic/version/长度` 校验；序号缺口/乱序/吞吐口径正确。
- 参数越界弹提示且不启动；目标跨段提示换网卡；目标是本机提示不经过物理网卡。
- 非法包计入 `Foreign` 且不计入 `Received`。
- Core 单元测试全过、`dotnet build` 零错误、`dotnet publish` 产出 exe。
- 当前状态：28/28 自检通过，publish 成功（SHA256 `19535bea…330332`）。

### 1.5 待确认问题（不阻塞已交付内容）
1. 是否需要把"只能绑定白名单网卡/只能向白名单网段发包"做成强制策略？当前是**提示后可继续**，不是拒绝。这属于新增需求，需产品决策。
2. 协议加固（校验 headerSize/保留字段/payloadSize 一致性）会改变 `Foreign` 计数口径，是否接受与原版行为的这一差异？原版 1:1 保真是既定约束，因此本次**只记录不改**。
3. 报告导出是否需要脱敏（机器名/IP）？取决于报告流转范围，当前按原版行为保留完整信息。

---

## 2. 发现清单（按风险等级）

### P1 — 高

**F-01 协议完整性：`payloadSize` 字段与实收包长不校验，统计可被伪造包污染**
- 位置：`ProbePacket.cs:42-56`（`TryRead` 只读 magic + version + 长度≥40）；`UdpReceiveWorker.cs:109-116`。
- 影响：头里的 `payloadSize`（偏移 32）可随意填写且被接受；接收端不核对它与 `received` 是否一致。任何能向监听端口发包的主机，只要知道公开 magic，就能注入满足最低校验的包，影响 `Received`/序号统计。协议格式公开在 `README.md:44-48`，无密钥。
- 证据：测试「ProbePacket payloadSize 与包长不符仍被接受」通过（现状记录）。
- 修复建议：在 `TryRead` 增加 `headerSize == 40`、保留字段为 0、`payloadSize == data.Length` 校验；不满足则计 `Foreign`。注意与原版 `Foreign` 口径差异（§1.5-2）。
- 优先级：P1，但依赖产品对保真度的决策。

**F-02 统计可被任意 sessionId 清零（拒绝服务式数据破坏）**
- 位置：`SequenceTracker.cs:32-40`——`sessionId != _sessionId` 即重置 received/lost/outOfOrder。
- 影响：攻击者（或上游设备故障/重启）发一个不同 sessionId 的合法头包，立刻把接收统计清零。丢包率与累计实收失真；长时间测试中尤其危险。
- 证据：测试「SequenceTracker 外部 sessionId 可清零统计」通过（现状记录）。这是**原版行为 1:1 保留**（`README.md:58`），不是复刻引入的回归。
- 修复建议：增加"会话切换需连续 N 包或显式重置按钮确认"策略；或把切换事件记入日志并冻结旧统计供对照。同样受保真约束。
- 优先级：P1（数据可信度），依赖产品决策。

**F-03 Core 层配置无校验可导致工作线程未捕获异常 → 进程终止（已修复）**
- 位置：审查前 `UdpSendWorker.Start` / `UdpReceiveWorker.Start` / `TcpWorker.Start` 只有 `ArgumentNullException.ThrowIfNull`；`UdpSendWorker.Loop:96` 用 `new byte[config.PayloadSize]`、`ProbePacket.Write` 在 buffer<40 时抛 `ArgumentException`，该异常在 `Thread` 内未捕获。
- 影响：任何程序化调用（复用 Core 库、未来接 CLI/API）传入 `PayloadSize=0` 会终止整个进程。UI 层有校验，所以 GUI 操作不受影响——这是**库边界缺陷**。
- 修复：新增 `Core/Services/ConfigValidator.cs`，三个 `Start` 入口统一调用；规则对齐 `PRD FR-07` 与 `TcpPanel.TryReadParams`。
- 验证：新增测试「Core 层拒绝非法配置」覆盖 8 种非法 SendConfig + 端口 0 + 非法 TCP size，全部被拒且 worker 未启动；合法配置测试通过。
- 优先级：P1（已关闭）。

### P2 — 中

**F-04 UDP 接收默认绑定 `0.0.0.0` 且无来源白名单**
- 位置：`ReceiveConfig.cs:7`（`LocalAddress = IPAddress.Any`）；`MainWindow.xaml.cs:25-33, 92`（"所有网卡"伪选项）；`UdpReceiveWorker.cs:38-42`。
- 影响：启动时即对所有网卡 19001 端口开放；局域网任意主机可发包。结合 F-01/F-02，可远程污染统计。`SO_REUSEADDR` 使端口可被其他进程共享绑定，进一步增加混淆风险。
- 修复建议：默认改为具体网卡；确实需要"所有网卡"时增加可选来源 IP 白名单，并在日志中记录非白名单来源。属于新增策略，见 §1.5-1。
- 优先级：P2。

**F-05 TCP 服务端无来源校验、单连接、无连接超时**
- 位置：`TcpWorker.cs:48-50, 156-168`（`Listen(4)`、`Accept()` 无过滤，`Receive` 阻塞直到对端关闭）。
- 影响：任意主机可抢占唯一连接槽位，造成测量拒绝服务；客户端连接被拒走 3 秒 `BeginConnect` 超时路径才记录错误（测试实测），期间 UI 停留在"发送中"。
- 修复建议：服务端校验对端 IP；为 `Accept`/`Receive` 设置超时；把连接拒绝错误即时上报 UI。
- 优先级：P2。

**F-06 资源消耗上限缺失**
- 位置：`UdpSendWorker.cs:13`（8 MiB 发送缓冲）、`UdpReceiveWorker.cs:13,86`（16 MiB 缓冲 + 每包 64 KiB 数组）、`WinmmTimer.cs:14-22`（进程级 `timeBeginPeriod(1)`）、`SendConfig.DurationSeconds <= 0` 无限发送。
- 影响：高频参数（0.2ms × 10000 包）可打满 CPU/带宽；`winmm` 1ms 定时器是**进程级全局副作用**，影响同机其他程序节能；无时长上限时测试可无限运行。
- 修复建议：限制 pps 上限并提示；`duration=0` 时增加"已运行 N 分钟"警告；`WinmmTimer` 用引用计数确保并发 worker 不会提前 `End1Ms`。
- 优先级：P2。

### P3 — 低

**F-07 `headerSize` 与保留字段不校验**
- 位置：`ProbePacket.cs:42-56`。篡改偏移 6/12/38 仍被接受（测试实证）。
- 影响：伪造包更容易通过最低校验；不影响内存安全（用 `Span` 切片，无越界）。
- 修复建议：同 F-01 一并处理。优先级 P3（与 F-01 合并修复）。

**F-08 报告导出含敏感信息 + CSV 公式注入**
- 位置：`ReportExporter.cs:8-12, 16-31, 34-58`；`MainWindow.cs:409-430`（报告含机器名、目标 IP、最近来源 IP、全部日志）；`TcpPanel.cs:271-281`（复制 TCP 报告含完整日志）。
- 影响：CSV 字段以 `=`/`+`/`-` 开头时，Excel/WPS 打开会当公式执行（测试实证）；机器名与内网拓扑随报告外发。
- 修复建议：CSV 对公式前缀加 `'` 或引号包裹；提供"脱敏导出"开关（机器名/IP 掩码化）。
- 优先级：P3。

**F-09 绑定失败/地址占用诊断信息不完整**
- 位置：`MainWindow.cs:218-221, 270-274` 只弹异常消息；`NicCatalog.cs:28-37` 掩码异常时静默降级为 /24。
- 影响：跨段误判曾发生（历史 bug 已修）；掩码异常降级会放过真实跨段目标，用户难以察觉。
- 修复建议：降级时写日志说明实际掩码来源；绑定失败提示补充占用进程查询。
- 优先级：P3。

---

## 3. 边界条件与异常场景覆盖

| 场景 | 状态 | 证据/测试 |
|---|---|---|
| 短包 / 错 magic / 错 version | 覆盖 | `ProbePacketRejects` |
| 超长包（200 KB）不越界 | 覆盖 | `OversizeSafe` |
| 序号 0 / 重复 / 换 session | 覆盖 | `SequenceZeroBoundary` / `SequenceNewSession` |
| /31、/32、IPv6 网段 | 覆盖 | `SameSubnetBoundaries` |
| 非本工具 UDP 包 → Foreign | 覆盖 | `ForeignPacketIntegration`（真实 socket） |
| TCP 连接被拒 → Errors/LastError | 覆盖 | `TcpRefusedRecordsError`（真实 socket，3.6s 超时路径） |
| TCP 端口占用 → 快速失败 | 覆盖 | `TcpPortInUseFails` |
| 未 Start 直接 Stop / 重复 Stop | 覆盖 | `StopIdempotent` |
| 非法 Core 配置 → 拒绝且不启动 | 覆盖（新增修复后） | `ConfigRejectsInvalid` |
| headerSize/保留字段/payloadSize 篡改 | 覆盖（现状记录） | 3 项 P1/P2 测试 |
| sessionId 注入清零统计 | 覆盖（现状记录） | `SessionHijackResetsStats` |
| CSV 公式注入 | 覆盖（现状记录） | `CsvFormulaStatus` |
| 无网卡 / 网卡热插拔 | 部分 | `LoadNics` 有刷新按钮；无自动化测试（需真实网卡环境） |
| 远端 TCP 连接打满服务端 | 未覆盖 | 需额外集成测试（F-05） |

---

## 4. 已实施的代码变更（最小改动）

| 文件 | 变更 | 原因 |
|---|---|---|
| `Core/Services/ConfigValidator.cs` | **新增**：纯函数参数校验，规则对齐 UI 层 | 消除 Core 库边界未捕获异常导致进程终止（F-03） |
| `Core/Services/UdpSendWorker.cs` | `Start` 改用 `ConfigValidator.Validate` | 同上 |
| `Core/Services/UdpReceiveWorker.cs` | 同上 | 同上 |
| `Core/Services/TcpWorker.cs` | 同上 | 同上 |
| `Tests/Program.cs` | 新增 14 项测试（失败路径/边界/注入/非法配置拒绝） | 补齐测试覆盖 |
| `src/.../publish/` | 重新发布，exe 已更新 | 交付可运行产物 |

未修改协议字节、未修改统计口径、未修改 UI 行为。

---

## 5. 性能、资源消耗与可维护性

- **性能**：绝对时刻调度 + `Thread.Sleep(10/1)/SpinWait` 混合等待，避免累积漂移；`winmm` 1ms 定时器提升精度但有进程级副作用（F-06）。250 ms UI 聚合刷新，socket I/O 不在 UI 线程——符合 PRD 非功能要求。
- **资源**：固定 24 MiB socket 缓冲 + 每包 64 KiB 临时数组；`AboveNormal` 线程优先级；无连接数/时长上限。属可控范围但需设上限（F-06）。
- **可维护性**：Core 不引用 WPF；测试项目零 NuGet 依赖、离线可跑；5 套主题用 DynamicResource；协议常量集中在 `ProbePacket`。主要债务是**原版行为 1:1 保真约束**使 F-01/F-02 无法单方面修复，需要产品决策。
- **分层边界**：审查前 Core 无校验、UI 有校验——职责不对称，已通过 `ConfigValidator` 收口。

---

## 6. 监控指标、告警项、回滚方案

### 6.1 可落地指标（工具自身已在 UI/报告暴露，可直接采集）
| 指标 | 来源字段 | 用途 |
|---|---|---|
| 发送 pps / Mbps / 累计 / 失败数 / 调度落后 | `SendSnapshot` | 发送端健康度 |
| 实收 / 缺口 / 乱序 / `Foreign` / 最近来源 | `ReceiveSnapshot` | 接收端完整性与注入检测 |
| TCP 写入次数 / 字节 / 错误 / 最后错误 | `TcpSnapshot` | TCP 链路质量 |
| 丢包率 = lost/(lost+received) | `MainWindow.FormatPercent` | 核心结论指标 |

### 6.2 告警项（建议阈值）
- `Foreign` 增量 > 0 → 有非本工具包注入（对应 F-01/F-04）。
- 接收 `Received` 在非用户操作时刻归零 → sessionId 被重置（F-02）。
- `ScheduleSlips` 持续增长 → 调度不达标，pps 目标不可信。
- `Errors > 0` 且 `LastError` 非空 → 绑定/连接失败。
- TCP 连接建立耗时 ≥ 3 s → 对端不可达或端口占用（F-05）。

### 6.3 回滚方案
- 代码回滚：本次改动仅涉及 5 个文件 + 1 个新增文件。`ConfigValidator.cs` 删除、三个 `Start` 恢复 `ArgumentNullException.ThrowIfNull(config)`、`Tests/Program.cs` 移除 14 项新增测试即可完全回退。
- 产物回滚：`publish/` 目录 exe 重新发布即可；上一版 exe SHA256 同为 `19535bea…330332`（apphost 未变，dll 已更新，以 dll 为准）。
- 配置/数据：工具无持久化数据、无注册表写入，无需数据回滚。
- 触发条件：若发现 Core 层拒绝某些原版允许的边界值导致互通失败，立即回滚 `ConfigValidator`。

### 6.4 验证清单（每次改动后执行）
```bash
cd E:/udp测试工具/src/UdpNicTester
dotnet run --project Tests/UdpNicTester.Tests.csproj -c Release   # 期望 28/28
dotnet publish App/UdpNicTester.csproj -c Release -o publish      # 期望 0 错误
# 双机互通（若具备条件）：接收端先监听 → 发送端选同网段网卡 → 端口一致
# 观察：Received ≈ Sent、Foreign=0、无 sessionId 重置告警
```

---

## 7. 优先级汇总

| 优先级 | 发现 | 影响范围 | 状态 |
|---|---|---|---|
| P1 | F-03 Core 配置无校验可终止进程 | Core 库调用方 | **已修复 + 回归测试** |
| P1 | F-01 payloadSize 不校验 | 所有 UDP 接收统计 | 待产品决策（保真冲突） |
| P1 | F-02 sessionId 可清零统计 | 所有 UDP 接收统计 | 待产品决策（原版行为） |
| P2 | F-04 默认 0.0.0.0 监听无白名单 | 网络暴露面 | 待产品决策 |
| P2 | F-05 TCP 无来源校验/无超时 | TCP 服务端 | 待办 |
| P2 | F-06 资源上限缺失 | 本机 CPU/带宽 | 待办 |
| P3 | F-07 headerSize/保留字段 | 协议完整性 | 与 F-01 合并 |
| P3 | F-08 报告敏感信息/CSV 注入 | 导出文件 | 待办 |
| P3 | F-09 诊断信息不完整 | 可维护性 | 待办 |

---

## 8. 审查边界声明
- 本次为**源码审查 + 本机真实 socket 集成测试**，未对远端主机/生产环境做任何操作。
- 未做：渗透测试、模糊测试全量、GUI 自动化全流程、双机跨网段实测（当前以太网 4 未插）。
- 所有"现状记录"类测试断言的是**当前实际行为**，用于锁定基线；修复后需同步更新断言。
