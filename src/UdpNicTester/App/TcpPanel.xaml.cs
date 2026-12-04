using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UdpNicTester.Core.Models;
using UdpNicTester.Core.Services;

namespace UdpNicTester.App;

/// <summary>TCP 模式面板：嵌入主窗口，UDP 协议路径完全独立。</summary>
public partial class TcpPanel : UserControl
{
    private readonly TcpWorker _client = new();
    private readonly TcpWorker _server = new();
    private readonly ThroughputMeter _sendMeter = new();
    private readonly ThroughputMeter _recvMeter = new();
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<NicAddress> _nics = Array.Empty<NicAddress>();
    private readonly NicAddress _anyNic = new()
    {
        Name = "所有网卡", Ip = "0.0.0.0", Address = IPAddress.Any,
        SpeedText = "-", StatusText = "先用这个测通"
    };
    private IReadOnlyList<NicAddress> _choices = Array.Empty<NicAddress>();
    private DateTime _lastRateLog = DateTime.MinValue;
    private bool _clientErrorLogged;
    private bool _serverErrorLogged;

    public TcpPanel()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        LoadNics();
        TcpSizeBox.Text = "1200";
        TcpIntervalBox.Text = "1";
        TcpBurstBox.Text = "10";
        TcpDurationBox.Text = "10";
        TcpRemoteIpBox.Text = "127.0.0.1";
        TcpRemotePortBox.Text = "19002";
        TcpListenPortBox.Text = "19002";
        Log("TCP 模式就绪：先在服务端点开始监听，再启动客户端连接。");
        Unloaded += (_, _) => StopAll();
    }

    /// <summary>退出程序时确保 TCP 线程停止。</summary>
    public void StopAll()
    {
        _timer.Stop();
        _client.Stop();
        _server.Stop();
    }

    /// <summary>切回 UDP 模式时停止 TCP 流量并复位按钮，避免后台占用端口。</summary>
    public void StopTraffic()
    {
        if (_client.IsRunning)
        {
            var s = _client.Snapshot();
            _client.Stop();
            TcpStartClientButton.IsEnabled = true;
            TcpStopClientButton.IsEnabled = false;
            TcpClientNicCombo.IsEnabled = true;
            Log($"TCP 客户端已停止（切换模式）：累计 {FormatBytes(s.Bytes)}。");
        }
        if (_server.IsRunning)
        {
            var s = _server.Snapshot();
            _server.Stop();
            TcpStartServerButton.IsEnabled = true;
            TcpStopServerButton.IsEnabled = false;
            TcpServerNicCombo.IsEnabled = true;
            Log($"TCP 服务端已停止（切换模式）：累计 {FormatBytes(s.Bytes)}。");
        }
    }

    /// <summary>模式切换回来时刷新网卡列表（USB 网卡可能热插拔）。</summary>
    public void RefreshNics() => LoadNics();

    private void LoadNics()
    {
        string? clientIp = (TcpClientNicCombo.SelectedItem as NicAddress)?.Ip;
        string? serverIp = (TcpServerNicCombo.SelectedItem as NicAddress)?.Ip;
        _nics = NicCatalog.List();
        _choices = new[] { _anyNic }.Concat(_nics).ToList();
        TcpClientNicCombo.ItemsSource = _choices;
        TcpServerNicCombo.ItemsSource = _choices;
        if (clientIp is not null) TcpClientNicCombo.SelectedItem = _choices.FirstOrDefault(n => n.Ip == clientIp);
        if (serverIp is not null) TcpServerNicCombo.SelectedItem = _choices.FirstOrDefault(n => n.Ip == serverIp);
        TcpClientNicCombo.SelectedItem ??= _anyNic;
        TcpServerNicCombo.SelectedItem ??= _anyNic;
    }

    private void TcpStartClient_Click(object sender, RoutedEventArgs e)
    {
        if (TcpClientNicCombo.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show("请选择 TCP 客户端绑定网卡。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!IPAddress.TryParse(TcpRemoteIpBox.Text.Trim(), out var remoteIp) ||
            !TryReadPort(TcpRemotePortBox.Text, out int port))
        {
            MessageBox.Show("TCP 目标 IP 或端口无效。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryReadParams(out int size, out double intervalMs, out int burst, out double duration)) return;

        try
        {
            _sendMeter.Reset();
            _clientErrorLogged = false;
            _client.Start(new TcpConfig
            {
                IsClient = true,
                LocalAddress = nic.Address,
                Remote = new IPEndPoint(remoteIp, port),
                PayloadSize = size,
                IntervalMs = intervalMs,
                Burst = burst,
                DurationSeconds = duration
            });
            TcpStartClientButton.IsEnabled = false;
            TcpStopClientButton.IsEnabled = true;
            TcpClientNicCombo.IsEnabled = false;
            Log($"TCP 客户端开始：{nic.Ip} -> {remoteIp}:{port}，每次 {size} 字节 × {burst}，周期 {intervalMs:0.###} ms。");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"TCP 连接失败：{ex.Message}", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TcpStopClient_Click(object sender, RoutedEventArgs e)
    {
        var s = _client.Snapshot();
        _client.Stop();
        TcpStartClientButton.IsEnabled = true;
        TcpStopClientButton.IsEnabled = false;
        TcpClientNicCombo.IsEnabled = true;
        Log($"TCP 客户端停止：累计 {FormatBytes(s.Bytes)}，{s.Writes:N0} 次写入，失败 {s.Errors:N0}。");
    }

    private void TcpStartServer_Click(object sender, RoutedEventArgs e)
    {
        if (TcpServerNicCombo.SelectedItem is not NicAddress nic)
        {
            MessageBox.Show("请选择 TCP 服务端绑定网卡。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!TryReadPort(TcpListenPortBox.Text, out int port))
        {
            MessageBox.Show("TCP 监听端口无效。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _recvMeter.Reset();
            _serverErrorLogged = false;
            _server.Start(new TcpConfig { IsClient = false, LocalAddress = nic.Address, Port = port });
            TcpStartServerButton.IsEnabled = false;
            TcpStopServerButton.IsEnabled = true;
            TcpServerNicCombo.IsEnabled = false;
            Log($"TCP 服务端开始：监听 {nic.Address}:{port}，等待客户端连接。");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"TCP 监听失败：{ex.Message}", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TcpStopServer_Click(object sender, RoutedEventArgs e)
    {
        var s = _server.Snapshot();
        _server.Stop();
        TcpStartServerButton.IsEnabled = true;
        TcpStopServerButton.IsEnabled = false;
        TcpServerNicCombo.IsEnabled = true;
        Log($"TCP 服务端停止：累计接收 {FormatBytes(s.Bytes)}，{s.Writes:N0} 次读取，失败 {s.Errors:N0}。");
    }

    private void Refresh()
    {
        var send = _client.Snapshot();
        var recv = _server.Snapshot();
        var sendRate = _sendMeter.Observe(send.Writes, send.Bytes, 0);
        var recvRate = _recvMeter.Observe(recv.Writes, recv.Bytes, 0);

        TcpSendText.Text = send.Running
            ? $"{sendRate.PacketsPerSecond:N0} 次/秒，{sendRate.MegabitsPerSecond:0.00} Mbps，累计 {FormatBytes(send.Bytes)}"
            : (send.Bytes > 0 ? $"已停止，累计 {FormatBytes(send.Bytes)}" : "0");
        TcpRecvText.Text = recv.Running
            ? $"{recvRate.PacketsPerSecond:N0} 次/秒，{recvRate.MegabitsPerSecond:0.00} Mbps，累计 {FormatBytes(recv.Bytes)}"
            : (recv.Bytes > 0 ? $"已停止，累计 {FormatBytes(recv.Bytes)}" : "0");

        if (!string.IsNullOrEmpty(send.LastError) && !_clientErrorLogged)
        {
            _clientErrorLogged = true;
            Log($"TCP 客户端错误：{send.LastError}（失败 {send.Errors:N0} 次）");
            TcpStartClientButton.IsEnabled = true;
            TcpStopClientButton.IsEnabled = false;
            TcpClientNicCombo.IsEnabled = true;
        }
        if (!string.IsNullOrEmpty(recv.LastError) && !_serverErrorLogged)
        {
            _serverErrorLogged = true;
            Log($"TCP 服务端错误：{recv.LastError}（失败 {recv.Errors:N0} 次）");
            TcpStartServerButton.IsEnabled = true;
            TcpStopServerButton.IsEnabled = false;
            TcpServerNicCombo.IsEnabled = true;
        }

        if ((DateTime.Now - _lastRateLog).TotalSeconds >= 1 && (send.Running || recv.Running))
        {
            _lastRateLog = DateTime.Now;
            if (send.Running && (sendRate.PacketsPerSecond > 0 || send.Bytes == 0))
                Log($"[速率] TCP 发送 {sendRate.PacketsPerSecond:N0} 次/秒  {sendRate.MegabitsPerSecond:0.00} Mbps  累计 {FormatBytes(send.Bytes)}");
            if (recv.Running && (recvRate.PacketsPerSecond > 0 || recv.Bytes == 0))
                Log($"[速率] TCP 接收 {recvRate.PacketsPerSecond:N0} 次/秒  {recvRate.MegabitsPerSecond:0.00} Mbps  累计 {FormatBytes(recv.Bytes)}");
        }
    }

    private bool TryReadParams(out int size, out double intervalMs, out int burst, out double duration)
    {
        size = 0; intervalMs = 0; burst = 0; duration = 0;
        if (!int.TryParse(TcpSizeBox.Text.Trim(), out size) || size < 8 || size > 1_000_000)
        {
            MessageBox.Show("TCP 每次写入需在 8–1000000 字节之间。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!double.TryParse(TcpIntervalBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out intervalMs) || intervalMs < 0.2 || intervalMs > 60000)
        {
            MessageBox.Show("TCP 间隔需在 0.2–60000 毫秒之间。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!int.TryParse(TcpBurstBox.Text.Trim(), out burst) || burst < 1 || burst > 10000)
        {
            MessageBox.Show("TCP 每次包数需在 1–10000 之间。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!double.TryParse(TcpDurationBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration) || duration < 0)
        {
            MessageBox.Show("TCP 时长需大于等于 0。", "TCP 模式", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private static bool TryReadPort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.00} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.00} KB",
        _ => $"{bytes} B"
    };

    private void Log(string message)
    {
        TcpLogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
        TcpLogBox.ScrollToEnd();
    }

    private void ClearTcpLog_Click(object sender, RoutedEventArgs e) => TcpLogBox.Clear();

    private void CopyTcpReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = _client.Snapshot();
            var r = _server.Snapshot();
            Clipboard.SetText($"TCP 测试 {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n发送：{FormatBytes(s.Bytes)} / {s.Writes:N0} 次 / 失败 {s.Errors:N0}\n接收：{FormatBytes(r.Bytes)} / {r.Writes:N0} 次 / 失败 {r.Errors:N0}\n{TcpLogBox.Text}");
            Log("TCP 结果已复制到剪贴板。");
        }
        catch (Exception ex) { Log($"复制失败：{ex.Message}"); }
    }
}
