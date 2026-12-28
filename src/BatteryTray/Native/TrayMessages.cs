using System.Runtime.InteropServices;

namespace BatteryTray.Native;

/// <summary>托盘隐藏消息窗口类名 + 进程间/线程间自定义消息。</summary>
public static class TrayMessages
{
    public const string WindowClassName = "BatteryTray.TrayMessageWindow";

    // 窗口消息
    public const int WM_APP_REFRESH = 0x8001;      // 立即刷新一次（UI → 托盘线程）
    public const int WM_APP_SET_INTERVAL = 0x8002;  // wParam = 新间隔毫秒
    public const int WM_APP_UPDATE_ICONS = 0x8003;  // 托盘线程内部：用最新电量重绘图标
    public const int WM_APP_SHUTDOWN = 0x8004;      // UI → 托盘线程：删图标、销毁窗口、退出消息循环
    public const int WM_APP_SHOW_PANEL = 0x8005;    // 托盘线程 → UI：打开/前置面板（也用于第二实例唤醒）
    public const int WM_APP_CALIBRATE_REFRESH = 0x8006; // 调整标定后重读
    public const int WM_APP_SYSTEM_NOTIFY = 0x8007; // 在托盘线程内发系统通知（产品图图标）

    public const int TIMER_ID = 1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>第二实例启动时找到已有实例的托盘窗口并请求前置面板。</summary>
    public static void SignalExistingInstance()
    {
        IntPtr hwnd = FindWindowW(WindowClassName, null);
        if (hwnd != IntPtr.Zero)
        {
            PostMessageW(hwnd, WM_APP_SHOW_PANEL, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
