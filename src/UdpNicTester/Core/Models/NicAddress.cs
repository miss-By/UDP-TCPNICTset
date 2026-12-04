using System.Net;

namespace UdpNicTester.Core.Models;

/// <summary>枚举出的一块网卡的一个 IPv4 地址。</summary>
public sealed class NicAddress
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Ip { get; set; } = "";
    public IPAddress Address { get; set; } = IPAddress.Any;
    public string SpeedText { get; set; } = "-";
    public string StatusText { get; set; } = "-";
    public bool IsUp { get; set; }
    public int PrefixLength { get; set; }

    /// <summary>下拉框显示文本：IP + 状态 + 速率 + 名称。</summary>
    public string ComboText
    {
        get => $"{Ip}   {StatusText}   {SpeedText}   {Name}";
    }

    public string DetailText => $"{Name}   {Ip}";

    /// <summary>DisplayMemberPath 绑定失败时的兜底显示，保证下拉项永远是可读文本。</summary>
    public override string ToString() => ComboText;
}
