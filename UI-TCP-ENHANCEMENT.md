# 网络TCP/UDP丢包测试程序 — UI 与双模式交付

日期：2026-12-03
范围：`src/UdpNicTester`（复刻版源码），原版 `UdpNicTester.exe` 未改动

---

## 1. 需求与结论

| 需求 | 实现 | 验证 |
|---|---|---|
| UI 参照原版**一样**布局 | 主窗口单页：说明区 + 左网卡 + 右上发送右下接收 + 日志 + 按钮，零 Tab | 复刻版 UIA dump 零 TabItem，原版 25 个关键标签全部命中 |
| **TCP 模式 + UDP 模式** | 同一主窗口顶部模式切换条（`UdpModeButton` / `TcpModeButton`），UDP 与 TCP 各自独立面板，互斥切换 | UIA 实测：UDP 模式 TCP 控件不可见；切到 TCP 后 18 个 TCP 控件可见、UDP 控件 0 个 |
| **程序名称** | 窗口标题 / About 弹窗统一为「网络TCP/UDP丢包测试程序」 | UIA 实测窗口名 `网络TCP/UDP丢包测试程序` |
| 美化 + 按钮分明 | 卡片圆角面板、强调色主按钮、分区标题、统计标签/数值成对显示、5 套主题 | GUI 启动正常，构建 0 警告 0 错误 |
| 日志实时滚动速率 | 每秒写 `[速率]` 行，`ScrollToEnd()` 自动滚动；空闲不刷屏 | TCP 打流时日志每秒输出速率 |
| 增加日志显示行数 | UDP / TCP 两个模式各有 220px 日志区 + "清空日志"按钮 | UIA 可见记录区与按钮 |

> 演进记录：TabControl → 独立 TCP 窗口 → **单窗口双模式**（当前）。原版零 Tab 的观感保留，同时把两种协议放在同一程序里按模式切换。

---

## 2. 双模式实现

### 文件

| 文件 | 作用 |
|---|---|
| `App/MainWindow.xaml` / `.cs` | 主窗口：标题 + 模式切换条 + UDP 面板 + 嵌入 `TcpPanel`；`SetMode(bool tcp)` 切换可见性 |
| `App/TcpPanel.xaml` / `.cs` | TCP 模式用户控件（由旧 `TcpWindow` 迁移而来，旧文件已删除） |
| `Core/Services/TcpConfig.cs` / `TcpWorker.cs` | TCP 核心（未改动） |

### 切换语义

- 切到 TCP：`TcpView.RefreshNics()` 刷新网卡 → 显示 TCP 面板 → 隐藏 UDP 面板
- 切回 UDP：`TcpView.StopTraffic()` 停止 TCP 客户端/服务端并复位按钮 → 显示 UDP 面板
- 退出：`TcpView.StopAll()` 停定时器与 worker
- 两套面板互不共享端口与统计对象，TCP 不复用 UDP 的 40 字节私有头

---

## 3. 原版 UI 对齐证据

原版 UIA 控件树导出：`original-ui-dump.txt`（95 行）
原版真实界面截图：`original-ui-reference.png`
复刻版 UIA 控件树导出：`replica-ui-dump-v4.txt`
复刻版视觉截图：`udp-visual-v4.png`

### 视觉差异修正（用户选择"仅修视觉差异"范围）
在保留卡片美化、5 套主题、模式条与新程序名的前提下，按原版截图修正三处：

| 差异项 | 原版 | 修正后复刻版 |
|---|---|---|
| 网卡列表 | 三行：名称粗体 / 描述灰色 / IP+状态+速率 | `NicList` 改 `DataTemplate` 三行绑定，UIA 实测每条目 5 个 Text 节点 |
| 长提示 | 淡黄色警告框 | 长提示包进半透明琥珀色 `Border`（#33FFC107 / #66FFB300） |
| 字段标签 | 标签在输入框上方 | UDP 发送/接收、TCP 客户端/服务器的字段改为 `StackPanel`(标签+输入) 置于 `WrapPanel` 内 |

未改：程序名、顶部模式条、5 套主题、底部按钮组、220px 日志区、UDP 协议与统计口径。

对齐的 25 个原版标签：
```
本机网卡 / 作为发送网卡 / 作为接收网卡 / 发送 / 接收 / 绑定网卡
目标 IP / 目标端口 / 包大小（字节） / 发送周期（毫秒） / 每周期包数
时长（秒，0=一直） / 1500 Hz / 1 ms × 1 包
当前发送 / 当前流量 / 累计发送 / 平均 / 失败
当前接收 / 当前丢包 / 累计实收 / 序号缺口 / 丢包率 / 复制结果 / 记录
```

---

## 4. 实时速率日志

`RefreshStats()` / `TcpPanel.Refresh()`（250 ms 定时器）中每秒写一次：

```
[速率] UDP 发送 12,345 包/秒  118.51 Mbps  累计 1,234,567 包
[速率] UDP 接收 12,340 包/秒  118.46 Mbps  实收 1,234,560  缺口 7
[速率] TCP 发送 10,008 次/秒  96.08 Mbps  累计 46.89 MB
[速率] TCP 接收 8,599 次/秒  96.08 Mbps  累计 46.89 MB
```

- `Log()` 追加后调用 `ScrollToEnd()` 自动滚动
- 仅活跃且有流量（或刚启动）时输出，空闲不刷屏

---

## 5. TCP 模式设计

- `Core/Services/TcpConfig.cs`：角色（客户端/服务端）、绑定地址、目标、端口、载荷、间隔、burst、时长
- `Core/Services/TcpWorker.cs`：
  - 客户端：`Socket(Stream)` → 可选绑定网卡 → 3 秒连接超时 → 绝对时刻调度发送
  - 服务端：绑定 IP:Port → Listen(4) → 接受单连接 → 循环 Receive 统计字节
  - 统计口径：TCP 是字节流，`Writes` = 写入/读取次数，`Bytes` = 实际字节数；**不计算序号缺口/乱序**
- GUI 默认值：`127.0.0.1:19002`，每次 1200 字节 × 10，间隔 1 ms，时长 10 s；服务端监听 `0.0.0.0:19002`

### 冒烟中发现并修掉的问题
1. 客户端选"所有网卡"曾误走服务端 Bind+Listen 分支 → 改为按角色显式分支
2. 绑定具体 IP 又连 127.0.0.1 源/目的不匹配 → Any 时不显式 Bind
3. worker 的 `LastError` 未给 UI 看 → 检测后写日志并复位按钮
4. 迁移面板时 `SetMode` 用了不存在的 `_sender.Running` → 改为 `IsRunning`

---

## 6. 验证记录

```
构建：dotnet build App/UdpNicTester.csproj -c Release → 0 警告 0 错误
自检：dotnet run --project Tests/UdpNicTester.Tests.csproj -c Release → 14 通过 0 失败
UIA 窗口名：网络TCP/UDP丢包测试程序
模式切换：UDP 模式 TCP 控件 0 个 → TCP 模式 TCP 控件 18 个、UDP 控件 0 个 → 切回 UDP 控件恢复
GUI TCP 回环（嵌入面板）：发送 49.04 MB / 接收 49.04 MB（精确一致），95.55 Mbps
日志：每秒 [速率] 行滚动
界面截图：udp-mode-final.png / tcp-mode-final.png
```

---

## 7. 注意事项

- UDP 40 字节私有头（`magic 0x54504455`）与统计口径未改动，协议 1:1 保持
- 顶层 `UdpView` 分隔为 4 行（说明 / 主体 / 日志 / 按钮），避免说明文字与主体重叠
- 工具项目 `Tools/UiaProbe` 保留 `tabselect` 命令与 `UIAPROBE_TITLE` 环境变量（当前双模式单窗口不再依赖，仍可用于其他多窗口场景）
- 本机以太网 4 已拔出，UDP 跨机打流需在网卡恢复后另行验证
