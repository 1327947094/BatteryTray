namespace BatteryTray;

public sealed partial class App
{
    private static int _exiting;

    /// <summary>UI 请求退出（面板“退出”按钮）：先停托盘（删图标），再关窗口、结束消息循环。</summary>
    public void RequestExit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
        Core.RuntimeLog.Write("[退出] RequestExit（用户点击退出）");

        try { Tray.TrayThread.Instance?.StopBlocking(); } catch { }

        try { DebugWindow?.AllowCloseOnExit(); DebugWindow?.Close(); } catch { }
        try { Popup?.AllowCloseOnExit(); Popup?.Close(); } catch { }
        try { MainWindow?.AllowCloseOnExit(); MainWindow?.Close(); } catch { }

        try { Exit(); } catch { Environment.Exit(0); }
    }

    /// <summary>程序最终退出兜底：确保托盘图标已清，绝不留僵尸。</summary>
    public static void ShutdownNow(int exitCode)
    {
        Core.RuntimeLog.Write($"[退出] ShutdownNow code={exitCode}");
        try { Tray.TrayThread.Instance?.StopBlocking(); } catch { }
        Environment.Exit(exitCode);
    }
}
