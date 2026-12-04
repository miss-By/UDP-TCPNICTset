using System.Runtime.InteropServices;

namespace UdpNicTester.Core.Services;

/// <summary>把 Windows 定时器精度临时提升到 1 ms；仅 Windows 有效。</summary>
internal static class WinmmTimer
{
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeEndPeriod(uint uPeriod);

    public static void Begin1Ms()
    {
        if (OperatingSystem.IsWindows()) timeBeginPeriod(1);
    }

    public static void End1Ms()
    {
        if (OperatingSystem.IsWindows()) timeEndPeriod(1);
    }
}
