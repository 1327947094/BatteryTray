using System.Runtime.InteropServices;

namespace BatteryTray.Native;

public static class WindowHelper
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>绕过前台锁定把窗口激活（托盘拉起的窗口常用）。</summary>
    [DllImport("user32.dll")]
    public static extern void SwitchToThisWindow(IntPtr hWnd, bool fUnknown);

    private const int SW_RESTORE = 9;

    public static IntPtr GetHandle(Microsoft.UI.Xaml.Window window)
        => WinRT.Interop.WindowNative.GetWindowHandle(window);

    /// <summary>把窗口带到前台；最小化时先恢复。</summary>
    public static void BringToFront(Microsoft.UI.Xaml.Window window)
    {
        IntPtr hwnd = GetHandle(window);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
        SwitchToThisWindow(hwnd, true); // 托盘点击场景下补一发，确保真正拿到激活
    }
}
