using System.Globalization;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using UdpNicTester.Core.Export;
using UdpNicTester.Core.Models;
using UdpNicTester.Core.Services;

namespace UdpNicTester.App;

/// <summary>
/// 原程序行为 1:1 的 WPF 主窗口。协议与统计在 Core 层，本类只负责 UI、参数校验与交互。
/// </summary>
public partial class MainWindow : Window
{
    private readonly UdpSendWorker _sender = new();
    private readonly UdpReceiveWorker _receiver = new();
    private readonly ThroughputMeter _sendMeter = new();
    private readonly ThroughputMeter _recvMeter = new();
    private DateTime _lastRateLog = DateTime.MinValue;
    private readonly DispatcherTimer _timer;
    private readonly NicAddress _anyNic = new()
    {
        Name = "所有网卡",
        Description = "0.0.0.0，和刚才的 PowerShell 测试一样",
        Ip = "0.0.0.0",
        Address = IPAddress.Any,
        SpeedText = "-",
        StatusText = "先用这个测通"
    };

    private IReadOnlyList<NicAddress> _nics = Array.Empty<NicAddress>();
    private IReadOnlyList<NicAddress> _recvChoices = Array.Empty<NicAddress>();
    private bool _ready;
    private bool _sendWasRunning;
    private bool _recvWasRunning;
    private bool _sendErrorLogged;
    private string? _sendInfo;
    private string? _recvInfo;
    private static readonly string[] ThemeNames = { "浅色", "深色", "深海蓝", "森林绿", "暖橙" };
    private static readonly string[] ThemeFiles =
    {
        "Themes/Light.xaml", "Themes/Dark.xaml", "Themes/Ocean.xaml", "Themes/Forest.xaml", "Themes/Amber.xaml"
    };
    private int _themeIndex;

    public string MachineName => Environment.MachineName;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => RefreshStats();
        _timer.Start();

        LoadNics();
        // 默认值来自双进程实测时 UIA 读取的原始 exe 控件初值（2026-12-02）
        SizeBox.Text = "1200";
        IntervalBox.Text = "0.667";
        BurstBox.Text = "100";
        DurationBox.Text = "10";
        RemotePortBox.Text = "19001";
        ListenPortBox.Text = "19001";
        UpdateTheory();

        _ready = true;
        Log("就绪。接收端先点开始接收，发送端再开始。两台电脑的端口要一致。");
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _sender.Stop();
        _receiver.Stop();
        TcpView.StopAll();
        base.OnClosed(e);
    }

    private void RefreshNics_Click(object sender, RoutedEventArgs e) => LoadNics();

    private void LoadNics()
    {
        string? sendIp = (SendNicCombo.SelectedItem as NicAddress)?.Ip;
        string? recvIp = (RecvNicCombo.SelectedItem as NicAddress)?.Ip;

        _nics = NicCatalog.List();
        _recvChoices = new[] { _anyNic }.Concat(_nics).ToList();

        SendNicCombo.ItemsSource = _nics;
        RecvNicCombo.ItemsSource = _recvChoices;
        NicList.ItemsSource = _nics;

        // 刷新后恢复原选择；首次/原选择已失效时给出可用默认值。
        // 接收端默认选“所有网卡”，保证界面上一定能看到这个选项。
        SendNicCombo.SelectedItem = _nics.FirstOrDefault(n => n.Ip == sendIp)
                                    ?? _nics.FirstOrDefault(n => n.IsUp)
                                    ?? _nics.FirstOrDefault();
        RecvNicCombo.SelectedItem = _recvChoices.FirstOrDefault(n => n.Ip == recvIp)
                                    ?? _anyNic;

        Log($"已刷新网卡，共 {_nics.Count} 个 IPv4 地址；接收端默认选中“所有网卡”。");
    }

    private void UseAsSender_Click(object sender, RoutedEventArgs e)
    {
        if (NicList.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show(this, "先在左侧选中一块网卡。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SendNicCombo.SelectedItem = _nics.FirstOrDefault(n => n.Ip == nic.Ip);
    }

    private void UseAsReceiver_Click(object sender, RoutedEventArgs e)
    {
        if (NicList.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show(this, "先在左侧选中一块网卡。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        RecvNicCombo.SelectedItem = _recvChoices.FirstOrDefault(n => n.Ip == nic.Ip);
    }

    private void Preset1500_Click(object sender, RoutedEventArgs e)
    {
        SizeBox.Text = "1500";
        IntervalBox.Text = "0.667";
        BurstBox.Text = "1";
    }

    private void Preset1Ms_Click(object sender, RoutedEventArgs e)
    {
        IntervalBox.Text = "1";
        BurstBox.Text = "1";
        SizeBox.Text = "1400";
    }

    private void SendParam_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateTheory();
    }

    private void UpdateTheory()
    {
        if (!TryReadSendParams(out int size, out double intervalMs, out int burst, out _, quiet: true))
        {
            TheoryText.Text = "参数无效。包大小 40–65000 字节，周期 0.2–60000 毫秒，每周期包数 1–10000。";
            return;
        }

        string note = size > 1472 ? "超过 1472 字节，会 IP 分片。" : "不超过以太网单包载荷。";
        double timesPerSecond = 1000.0 / intervalMs;
        double pps = timesPerSecond * burst;
        double mbps = pps * size * 8.0 / 1_000_000.0;
        TheoryText.Text = $"约 {timesPerSecond:0.#} 次/秒，每次 {burst} 包，目标 {pps:N0} 包/秒，{mbps:0.00} Mbps。{note}";
    }

    private void StartSend_Click(object sender, RoutedEventArgs e)
    {
        if (SendNicCombo.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show(this, "请选择发送网卡。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!IPAddress.TryParse(RemoteIpBox.Text.Trim(), out var remoteIp))
        {
            MessageBox.Show(this, "目标 IP 无效。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryReadPort(RemotePortBox.Text, out int port))
        {
            MessageBox.Show(this, "目标端口无效。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryReadSendParams(out int size, out double intervalMs, out int burst, out double duration, quiet: false))
            return;

        if (!nic.Address.Equals(IPAddress.Any) && !NicCatalog.SameSubnet(nic.Address, nic.PrefixLength, remoteIp))
        {
            var better = _nics.FirstOrDefault(n => NicCatalog.SameSubnet(n.Address, n.PrefixLength, remoteIp));
            string suggestion = better is not null
                ? $"\n\n改用 {better.Ip}（{better.Name}）发送？"
                : "";
            var result = MessageBox.Show(this,
                $"当前发送网卡是 {nic.Ip}（{nic.Name}），和目标 {remoteIp} 不在同一网段，包发不出去。{suggestion}",
                "UDP 网卡测试", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.Cancel) return;
            if (result == MessageBoxResult.Yes && better is not null) nic = better;
        }

        if (NicCatalog.IsLocalAddress(remoteIp, _nics))
        {
            var result = MessageBox.Show(this,
                "目标 IP 是本机地址。Windows 会在协议栈内部把包交给接收端，数据不经过物理网卡，不能用来判断网卡丢包。\n\n仍然继续？",
                "UDP 网卡测试", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;
        }

        var config = new SendConfig
        {
            LocalAddress = nic.Address,
            Remote = new IPEndPoint(remoteIp, port),
            PayloadSize = size,
            IntervalMs = intervalMs,
            Burst = burst,
            DurationSeconds = duration
        };

        try
        {
            _sendMeter.Reset();
            _sender.Start(config);
            _sendInfo = $"开始: {DateTime.Now:HH:mm:ss}    网卡: {nic.Ip} / {nic.Name}    绑定: {nic.Address}:0    目标: {remoteIp}:{port}" +
                        $"\n包大小: {size} 字节    周期: {intervalMs:0.###} ms    每周期: {burst} 包    时长设置: {duration} s";
            _sendWasRunning = false;
            _sendErrorLogged = false;
            SetSendUi(true);
            Log($"发送开始：{nic.Name} {nic.Ip} -> {remoteIp}:{port}，{size} 字节，每 {intervalMs:0.###} ms 发 {burst} 包。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"发送端绑定失败：{ex.Message}", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void StopSend_Click(object sender, RoutedEventArgs e)
    {
        _sender.Stop();
        SetSendUi(false);
    }

    private void StopSend(bool log)
    {
        var s = _sender.Snapshot();
        _sender.Stop();
        SetSendUi(false);
        if (log)
            Log($"发送停止：累计 {s.Packets:N0} 包，{s.Bytes} 字节，失败 {s.Errors:N0}，调度落后 {s.ScheduleSlips:N0} 次。");
    }

    private void StartRecv_Click(object sender, RoutedEventArgs e)
    {
        if (RecvNicCombo.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show(this, "请选择接收网卡。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryReadPort(ListenPortBox.Text, out int port))
        {
            MessageBox.Show(this, "监听端口无效。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _recvMeter.Reset();
            _receiver.Start(new ReceiveConfig { LocalAddress = nic.Address, Port = port });
            _recvInfo = $"开始: {DateTime.Now:HH:mm:ss}    网卡: {nic.Ip} / {nic.Name}    绑定: {nic.Address}:{port}";
            _recvWasRunning = false;
            SetRecvUi(true);

            if (nic.Address.Equals(IPAddress.Any))
            {
                var connected = string.Join("、", _nics.Where(n => n.IsUp).Select(n => n.Ip));
                Log($"接收开始：正在监听 0.0.0.0:{port}（所有网卡）。发送端目标填本机测试网卡 IP，当前已连接：{connected}。");
            }
            else
            {
                Log($"接收开始：只监听 {nic.Address}:{port}。发送端目标必须填 {nic.Ip}，填本机其他 IP 会收不到。");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"接收端绑定失败：{ex.Message}\n端口可能已被占用，或需要允许防火墙。",
                "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void StopRecv_Click(object sender, RoutedEventArgs e)
    {
        _receiver.Stop();
        SetRecvUi(false);
    }

    private void StopRecv(bool log)
    {
        var s = _receiver.Snapshot();
        _receiver.Stop();
        SetRecvUi(false);
        if (log)
            Log($"接收停止：实收 {s.Received:N0}，缺口 {s.Lost:N0}，丢包率 {FormatPercent(s.Lost, s.Received)}，乱序/重复 {s.OutOfOrder:N0}。");
    }

    private void RefreshStats()
    {
        // 发送
        var send = _sender.Snapshot();
        var sendRate = _sendMeter.Observe(send.Packets, send.Bytes, 0);
        SendPpsText.Text = $"{sendRate.PacketsPerSecond:N0} 包/秒";
        SendMbpsText.Text = $"{sendRate.MegabitsPerSecond:0.00} Mbps";
        SendTotalText.Text = $"{send.Packets:N0} 包 / {FormatBytes(send.Bytes)}";
        SendAvgText.Text = $"{AveragePps(send.Packets, send.ElapsedSeconds):N0} 包/秒，失败 {send.Errors:N0}";

        if (send.Running) { _sendWasRunning = true; SetSendUi(true); }
        else if (_sendWasRunning)
        {
            _sendWasRunning = false;
            SetSendUi(false);
            Log($"发送结束：累计 {send.Packets:N0} 包，平均 {AveragePps(send.Packets, send.ElapsedSeconds):N0} 包/秒，失败 {send.Errors:N0}。");
        }
        if (!string.IsNullOrEmpty(send.LastError) && !_sendErrorLogged)
        {
            _sendErrorLogged = true;
            Log($"发送失败：{send.LastError}。请确认目标 IP 是对方正在监听的网卡地址。");
        }

        // 接收
        var recv = _receiver.Snapshot();
        var recvRate = _recvMeter.Observe(recv.Received, recv.Bytes, recv.Lost);
        RecvPpsText.Text = $"{recvRate.PacketsPerSecond:N0} 包/秒";
        RecvMbpsText.Text = $"{recvRate.MegabitsPerSecond:0.00} Mbps";
        RecvLossPpsText.Text = $"{recvRate.LostPerSecond:N0} 包/秒";
        RecvTotalText.Text = $"{recv.Received:N0} 包 / {FormatBytes(recv.Bytes)}";
        RecvLostText.Text = $"{recv.Lost:N0}    最高序号 {recv.Highest:N0}";
        RecvLossRateText.Text = FormatPercent(recv.Lost, recv.Received);
        RecvLossRateText.Foreground = recv.Lost > 0
            ? (Brush)FindResource("WarnBrush") : (Brush)FindResource("OkBrush");

        string extra = recv.HasSession
            ? $"最近来源 {recv.LastFrom}    乱序/重复 {recv.OutOfOrder:N0}    非本工具包 {recv.Foreign:N0}    已监听 {recv.ElapsedSeconds:0.0} 秒"
            : (recv.Running ? "还没有收到任何包" : $"乱序/重复 {recv.OutOfOrder:N0}    非本工具包 {recv.Foreign:N0}    已监听 {recv.ElapsedSeconds:0.0} 秒");
        RecvExtraText.Text = extra;

        if (recv.Running) { _recvWasRunning = true; SetRecvUi(true); }
        else if (_recvWasRunning)
        {
            _recvWasRunning = false;
            SetRecvUi(false);
            Log($"接收中断：实收 {recv.Received:N0}，缺口 {recv.Lost:N0}，丢包率 {FormatPercent(recv.Lost, recv.Received)}。");
        }

        // 每秒把实时速率写入日志（UDP 与 TCP 同时活跃时分别输出）
        if ((DateTime.Now - _lastRateLog).TotalSeconds >= 1 &&
            (send.Running || recv.Running))
        {
            _lastRateLog = DateTime.Now;
            if (send.Running)
                Log($"[速率] UDP 发送 {sendRate.PacketsPerSecond:N0} 包/秒  {sendRate.MegabitsPerSecond:0.00} Mbps  累计 {send.Packets:N0} 包");
            if (recv.Running)
                Log($"[速率] UDP 接收 {recvRate.PacketsPerSecond:N0} 包/秒  {recvRate.MegabitsPerSecond:0.00} Mbps  实收 {recv.Received:N0}  缺口 {recv.Lost:N0}");
        }
    }

    private void SetSendUi(bool running)
    {
        StartSendButton.IsEnabled = !running;
        StopSendButton.IsEnabled = running;
        SendNicCombo.IsEnabled = !running;
        RemoteIpBox.IsEnabled = !running;
        RemotePortBox.IsEnabled = !running;
        SizeBox.IsEnabled = !running;
        IntervalBox.IsEnabled = !running;
        BurstBox.IsEnabled = !running;
        DurationBox.IsEnabled = !running;
    }

    private void SetRecvUi(bool running)
    {
        StartRecvButton.IsEnabled = !running;
        StopRecvButton.IsEnabled = running;
        RecvNicCombo.IsEnabled = !running;
        ListenPortBox.IsEnabled = !running;
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ReportExporter.ToText(BuildReport()));
            Log("结果已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            Log($"复制失败：{ex.Message}");
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e) => ExportReport("csv", ReportExporter.ToCsv);

    private void ExportJson_Click(object sender, RoutedEventArgs e) => ExportReport("json", ReportExporter.ToJson);

    private void ExportReport(string extension, Func<ReportData, string> serialize)
    {
        var dialog = new SaveFileDialog
        {
            Filter = $"{extension.ToUpperInvariant()} 文件|*.{extension}",
            FileName = $"UdpNicTester-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, serialize(BuildReport()));
            Log($"报告已导出：{dialog.FileName}");
        }
        catch (Exception ex)
        {
            Log($"导出失败：{ex.Message}");
        }
    }

    private ReportData BuildReport()
    {
        var send = _sender.Snapshot();
        var recv = _receiver.Snapshot();
        string sendText = _sendInfo is null
            ? "还没有开始过发送或接收。"
            : _sendInfo +
              $"\n累计发送: {send.Packets:N0} 包    {FormatBytes(send.Bytes)}" +
              $"\n平均发送: {AveragePps(send.Packets, send.ElapsedSeconds):N0} 包/秒" +
              $"\n发送失败: {send.Errors:N0}    调度落后: {send.ScheduleSlips:N0}" +
              $"\n目标发送: {_sendInfo}";
        string recvText = _recvInfo is null
            ? "还没有开始过发送或接收。"
            : _recvInfo +
              $"\n实收: {recv.Received:N0}" +
              $"\n平均接收: {AveragePps(recv.Received, recv.ElapsedSeconds):N0} 包/秒" +
              $"\n序号缺口: {recv.Lost:N0}" +
              $"\n丢包率: {FormatPercent(recv.Lost, recv.Received)}" +
              $"\n乱序/重复: {recv.OutOfOrder:N0}" +
              $"\n非本工具包: {recv.Foreign:N0}" +
              $"\n最高序号: {recv.Highest:N0}";
        return new ReportData(MachineName, DateTimeOffset.Now, sendText, recvText);
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    /// <summary>模式切换：UDP 与 TCP 共用主窗口，不同时运行，避免端口/资源争用。</summary>
    private void SetMode(bool tcp)
    {
        if (tcp)
        {
            // 切到 TCP 前停止 UDP，防止后台统计与 socket 占用
            if (_sender.IsRunning) _sender.Stop();
            if (_receiver.IsRunning) _receiver.Stop();
            SetSendUi(false);
            SetRecvUi(false);
            TcpView.RefreshNics();
        }
        UdpView.Visibility = tcp ? Visibility.Collapsed : Visibility.Visible;
        TcpView.Visibility = tcp ? Visibility.Visible : Visibility.Collapsed;
        UdpModeButton.Background = tcp
            ? (System.Windows.Media.Brush)FindResource("HeaderBackground")
            : (System.Windows.Media.Brush)FindResource("AccentSoftBrush");
        TcpModeButton.Background = tcp
            ? (System.Windows.Media.Brush)FindResource("AccentSoftBrush")
            : (System.Windows.Media.Brush)FindResource("HeaderBackground");
        UdpModeButton.FontWeight = tcp ? FontWeights.Normal : FontWeights.Bold;
        TcpModeButton.FontWeight = tcp ? FontWeights.Bold : FontWeights.Normal;
    }

    private void UdpMode_Click(object sender, RoutedEventArgs e)
    {
        TcpView.StopTraffic();
        SetMode(false);
    }

    private void TcpMode_Click(object sender, RoutedEventArgs e) => SetMode(true);

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "网络TCP/UDP丢包测试程序\n\nUDP 使用 40 字节私有探测头（magic 0x54504455）做丢包与乱序统计；\nTCP 为独立吞吐测试模式，使用字节流计数，不计算序号缺口。\n\n支持 5 套主题与 CSV/JSON 报告导出。",
            "网络TCP/UDP丢包测试程序", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _themeIndex = (_themeIndex + 1) % ThemeNames.Length;
        var dicts = Application.Current.Resources.MergedDictionaries;
        dicts.Clear();
        dicts.Add(new ResourceDictionary
        {
            Source = new Uri(ThemeFiles[_themeIndex], UriKind.Relative)
        });
        // Application 级资源切换后，主窗口与 TCP 窗口的 DynamicResource 自动跟随
        ThemeButton.Content = $"主题: {ThemeNames[_themeIndex]}";
    }

    private bool TryReadSendParams(out int size, out double intervalMs, out int burst, out double duration, bool quiet)
    {
        size = 0; intervalMs = 0; burst = 0; duration = 0;
        if (!int.TryParse(SizeBox.Text.Trim(), out size) || size < 40 || size > 65000)
        {
            if (!quiet) MessageBox.Show(this, "包大小需在 40–65000 字节之间。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!TryParseDouble(IntervalBox.Text, out intervalMs) || intervalMs < 0.2 || intervalMs > 60000)
        {
            if (!quiet) MessageBox.Show(this, "发送周期需在 0.2–60000 毫秒之间。1500 Hz 填 0.667。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!int.TryParse(BurstBox.Text.Trim(), out burst) || burst < 1 || burst > 10000)
        {
            if (!quiet) MessageBox.Show(this, "每周期包数需在 1–10000 之间。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!TryParseDouble(DurationBox.Text, out duration) || duration < 0)
        {
            if (!quiet) MessageBox.Show(this, "时长需大于等于 0。0 表示一直发送，手动停止。", "UDP 网卡测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private static bool TryParseDouble(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryReadPort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private static double AveragePps(long packets, double seconds) => seconds <= 0 ? 0 : packets / seconds;

    private static string FormatPercent(long lost, long received)
    {
        double total = lost + received;
        if (total <= 0) return "0.00%";
        double value = lost / total * 100.0;
        return value < 0.01 ? "0%" : $"{value:0.00}%";
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.00} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.00} KB",
        _ => $"{bytes} B"
    };

    private void Log(string message)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
        LogBox.ScrollToEnd();
    }
}
