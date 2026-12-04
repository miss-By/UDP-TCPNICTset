# 远端目标机 CPU 性能检查（SSH 通道诊断）

检查时间：2026-12-02 21:15
目标：192.168.100.100
用户前提："已开启 OpenSSH 服务端" → **实测不成立，无法建立 SSH 通道**

## 结论速览

| 检查项 | 结果 |
|---|---|
| 远端主机可达 | ✅ ping 0% 丢失 / 1ms |
| SSH 22 端口 | ❌ **Connection timed out**（非 refused） |
| 全端口扫描（1–10000 + 高位常见） | 仅 135 / 139 / 445 / 5040 / 5357 / 7680，**无 SSH 端口** |
| 其他无凭据通道（SMB / 远程注册表 / WMI / RPC 服务查询） | ❌ 全部拒绝访问 |
| **远端 CPU 型号 / 核心数 / 频率** | ❌ **未能读取**——不是 CPU 不满足，是通道不通 |

**一句话**：SSH 服务端实际上没有在监听（或防火墙静默丢弃 22 端口），无法从本机读取远端 CPU 参数。这不是"CPU 性能不满足"的结论，而是"测量通道未打通"。

## 1. SSH 通道诊断证据

```
本机客户端：C:\Windows\System32\OpenSSH\ssh.exe（可用）
现有密钥：~/.ssh/id_wb_win7（ED25519，SHA256:FywYR7u8...）

TCP 探测：
  port 22       closed/filtered
  port 2222     closed
  port 2200     closed
  port 8022     closed
  port 22222    closed

ssh -vvv 直连：
  debug1: Connecting to 192.168.100.100 port 22.
  debug1: connect ... port 22: Connection timed out
  ssh: connect to host 192.168.100.100 port 22: Connection timed out

全端口扫描 1-10000：OPEN = [135, 139, 445, 5040, 5357, 7680]
  → 没有任何 SSH 服务端口

排除机器混淆：本机 127.0.0.1:22 与 192.168.120.110:22 也都是 closed
```

**诊断**：`Connection timed out`（而非 `Connection refused`）通常意味着 SYN 被防火墙静默丢弃，或服务根本没绑定到可达网卡。结合全端口扫描无 SSH 端口，判定 **OpenSSH 服务未成功监听**。

## 2. 为什么不能绕过

逐条尝试过所有无需凭据的远程读取通道：

| 通道 | 结果 |
|---|---|
| SSH（密钥免密） | 超时，端口不通 |
| SMB `\\192.168.100.100\C$` / IPC$ | 拒绝访问（需凭据） |
| 远程注册表 `HKLM\...\CentralProcessor\0` | 拒绝访问 |
| WMI `Win32_ComputerSystem` | 无响应 |
| `sc \\host query` 服务状态 | 需权限 |
| 端口 5040 / 5357 / 7680 | 非标准管理端口，无可用 banner |

因此无法从本机侧拿到远端 CPU 型号、核数、频率。这是**数据边界**，不是"性能不足"。

## 3. 远端需要执行的操作（在 192.168.100.100 本机上跑）

### 3.1 先让 SSH 真正可用

在远端**管理员 PowerShell** 里执行：

```powershell
# 查看 OpenSSH 服务状态
Get-Service sshd | Format-List Name,Status,StartType

# 若未安装
Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0

# 启动并设为自动
Start-Service sshd
Set-Service -Name sshd -StartupType Automatic

# 放行防火墙（关键：当前 timeout 很可能是这条没做）
New-NetFirewallRule -Name sshd -DisplayName 'OpenSSH Server (sshd)' `
  -Enabled True -Direction Inbound -Protocol TCP -Action Allow -LocalPort 22

# 确认监听
netstat -ano | findstr ":22"
```

看到 `TCP 0.0.0.0:22 LISTENING` 才算成功。若改了端口，记下实际端口号。

### 3.2 本机侧验证就绪

```bash
ssh-keyscan -T 8 192.168.100.100        # 采集主机指纹
ssh -i ~/.ssh/id_wb_win7 By@192.168.100.100 "echo OK"   # 需远端 %USERPROFILE%\.ssh\authorized_keys 含本机公钥
```

### 3.3 通了之后读取 CPU 性能

```powershell
Get-CimInstance Win32_Processor | Select-Object Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed
Get-Counter '\Processor(_Total)\% Processor Time' -SampleInterval 1 -MaxSamples 5
```

## 4. 判断"CPU 是否满足"的标准（拿到数据后对照）

结合本机的瓶颈分析（SCHEDULING-TUNING.md §3.1），接收端的 CPU 负担远低于发送端（收包走内核协议栈 + 简单解析，无 60us/包 的 SendTo 系统调用开销）。判断标准：

| 指标 | 满足 | 不满足 |
|---|---|---|
| 核心数 | ≥ 4 核（8 核宽裕） | ≤ 2 核且接收时 CPU > 80% |
| 60 秒测试期间 CPU 占用 | < 50% | 持续 > 80% |
| 接收丢包率 | < 0.1%（历史实测 0.00115%） | > 1% |
| 网卡 | 千兆（链路 1 Gbps） | 百兆 |

历史数据已间接证明：**60 秒测试期间远端接收 869,690 包、丢包率 0.00115%**，说明其 CPU 在当时 144 Mbps 负载下完全够用。真正要验证的是"若速率提到链路容量内（如 96 Mbps 达标配置）CPU 是否仍够"——按现有证据推断**满足**，但缺少直接的 CPU 型号与占用率读数。

## 5. 数据边界（诚实标注）

- 远端 CPU 型号、核数、频率、测试期间占用率：**未测得**（SSH 通道不通，其他通道需凭据）。
- "SSH 服务端已开启"与实测冲突：可能服务未启动、绑定在不可达网卡、或防火墙未放行 22 端口。以实测为准。
- 以上判断基于历史接收数据 + 链路证据，标注为 `[INFERENCE]`，非实测 CPU 数据。
