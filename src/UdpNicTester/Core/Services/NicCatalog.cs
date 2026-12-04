using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UdpNicTester.Core.Models;

namespace UdpNicTester.Core.Services;

/// <summary>枚举本机非回环 IPv4 地址；按“已连接优先 + 名称不区分大小写”排序。</summary>
public static class NicCatalog
{
    public static IReadOnlyList<NicAddress> List()
    {
        var result = new List<NicAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties properties;
            try { properties = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }

            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(unicast.Address)) continue;

                // 部分驱动（尤其 USB 网卡）在链路抖动时会把 PrefixLength 报成 0 或 >32。
                // 直接用异常值会让 SameSubnet 判跨段，导致同网段目标被误报。此处先修正。
                int prefix = unicast.PrefixLength;
                if (prefix <= 0 || prefix > 32)
                {
                    try
                    {
                        var mask = unicast.IPv4Mask;
                        if (mask is not null) prefix = MaskToPrefixLength(mask);
                    }
                    catch (NetworkInformationException) { }
                    if (prefix <= 0 || prefix > 32) prefix = 24; // 保守默认，宁可放过不可误报
                }

                result.Add(new NicAddress
                {
                    Name = nic.Name,
                    Description = nic.Description,
                    Ip = unicast.Address.ToString(),
                    Address = unicast.Address,
                    SpeedText = FormatSpeed(nic.Speed),
                    StatusText = FormatStatus(nic.OperationalStatus),
                    IsUp = nic.OperationalStatus == OperationalStatus.Up,
                    PrefixLength = prefix
                });
            }
        }

        return result
            .OrderByDescending(n => n.IsUp)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 判断目标是否为本机自己的地址（含回环）。
    /// 注意：不能用同网段判断——同网段的远端目标机（如 192.168.100.111 对 192.168.100.102）
    /// 会被误判为“本机”，导致每次向远端发送都弹警告。
    /// </summary>
    public static bool IsLocalAddress(IPAddress address, IEnumerable<NicAddress> nics)
    {
        if (IPAddress.IsLoopback(address)) return true;
        return nics.Any(n => n.Address.Equals(address));
    }

    public static bool SameSubnet(IPAddress local, int prefixLength, IPAddress remote)
    {
        // 掩码无效时不再直接判跨段：按 /24 保守判断，避免 192.168.100.102 与
        // 192.168.100.111 这种明显同段地址被误报（原逻辑 prefixLength=0 直接返回 false）。
        if (prefixLength <= 0 || prefixLength > 32) prefixLength = 24;
        var a = local.GetAddressBytes();
        var b = remote.GetAddressBytes();
        if (a.Length != 4 || b.Length != 4) return false;

        int whole = prefixLength / 8;
        int remainder = prefixLength % 8;
        for (int i = 0; i < whole; i++)
            if (a[i] != b[i]) return false;

        if (remainder == 0) return true;
        int mask = (255 << (8 - remainder)) & 0xFF;
        return (a[whole] & mask) == (b[whole] & mask);
    }

    /// <summary>从点分十进制子网掩码推导前缀长度；非连续掩码返回 0。</summary>
    private static int MaskToPrefixLength(IPAddress mask)
    {
        var bytes = mask.GetAddressBytes();
        if (bytes.Length != 4) return 0;
        uint v = 0;
        foreach (var b in bytes) v = (v << 8) | b;
        int prefix = 0;
        while (v != 0 && (v & 0x8000_0000u) != 0) { prefix++; v <<= 1; }
        return v == 0 ? prefix : 0; // 剩余位必须全 0，否则掩码不连续
    }

    private static string FormatStatus(OperationalStatus status) => status switch
    {
        OperationalStatus.Up => "已连接",
        OperationalStatus.Down => "未连接",
        OperationalStatus.Dormant => "休眠",
        OperationalStatus.LowerLayerDown => "下层断开",
        OperationalStatus.NotPresent => "不存在",
        OperationalStatus.Testing => "检测中",
        _ => status.ToString()
    };

    private static string FormatSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0) return "-";
        double mbps = bitsPerSecond / 1_000_000.0;
        return mbps < 1000 ? $"{mbps:0.#} Mbps" : $"{mbps / 1000:0.##} Gbps";
    }
}
