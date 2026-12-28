using System.Runtime.InteropServices;

namespace BatteryTray;

/// <summary>进程级一次性初始化（DPI 等）。清单里已声明 PerMonitorV2，这里做兑底。</summary>
public static class RuntimeHelpers
{
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    public static void Prepare()
    {
        // 清单已声明时此调用会失败（ERROR_ACCESS_DENIED），无害
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }
}
