using Microsoft.UI.Xaml;

namespace BatteryTray;

public sealed partial class App : Application
{
    public static App Instance { get; private set; } = null!;

    /// <summary>主线程 DispatcherQueue，供后台（托盘线程）投递回 UI。</summary>
    public Microsoft.UI.Dispatching.DispatcherQueue UiDispatcher { get; private set; } = null!;

    public MainWindow? MainWindow { get; private set; }
    public PopupWindow? Popup { get; private set; }
    public DebugWindow? DebugWindow { get; private set; }

    public App()
    {
        Instance = this;
        InitializeComponent();

        // UI 线程未处理异常：记日志并尝试继续运行（避免“几分钟后莫名退出”无迹可查）
        UnhandledException += (_, e) =>
        {
            Core.RuntimeLog.WriteException("UI未处理", e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        UiDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        // 配置文件丢失时自愈：用默认值立即落盘（含 MonitorKeyboard=true）
        try { Core.SettingsStore.Save(Core.SettingsStore.Load()); } catch { }

        // 预解码托盘字形（托盘线程之后同步取用）
        _ = Assets.AssetStore.PreloadGlyphsAsync();

        // 低电量 → Windows 系统通知（托盘气泡 NIF_INFO）
        Core.LowBatteryMonitor.Alert += (r, threshold) =>
        {
            UiDispatcher?.TryEnqueue(() =>
            {
                try
                {
                    Tray.TrayThread.Instance?.ShowSystemNotification(
                        "低电量提醒", $"{r.DisplayName} 电量仅剩 {r.Percent}%", r.Key);
                }
                catch { }
            });
        };

        // 桌面链接（幂等，只放链接不复制文件）
        try { Shell.DesktopLinkManager.EnsureLinks(); }
        catch (Exception ex) { Native.ConsoleHelper.WriteLine($"[desktop-links] {ex}"); }

        // 托盘线程（隐藏消息窗口 + SetTimer + 单图标轮播）
        try
        {
            Tray.TrayThread.Start(UiDispatcher, Core.SettingsStore.IntervalMs());
            Native.ConsoleHelper.WriteLine("[tray] started");
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"[tray] 启动失败: {ex}");
        }

        ShowMainWindow();
    }

    public void ShowMainWindow()
    {
        // 打开主界面时顺带收起弹窗（防残留）
        try { Popup?.Hide(); } catch { }
        if (MainWindow == null)
        {
            MainWindow = new MainWindow();
        }
        MainWindow.ActivateAndForeground();
    }

    /// <summary>托盘单击：在托盘图标正上方（水平居中对齐图标）弹出弹窗；图标矩形无效时退回光标位置。</summary>
    public void ShowPopup((int x, int y, int w, int h) iconRect, (int x, int y) cursor)
    {
        Popup ??= new PopupWindow();
        if (iconRect.w > 0)
            Popup.ShowAboveIcon(iconRect.x, iconRect.y, iconRect.w, iconRect.h);
        else
            Popup.ShowAt(cursor.x, cursor.y);
    }

    public void EnsureDebugWindow()
    {
        if (DebugWindow == null)
        {
            DebugWindow = new DebugWindow();
            DebugWindow.Closed += (_, _) => DebugWindow = null;
        }
        try { DebugWindow.AppWindow.Show(); } catch { }
        DebugWindow.OnBatteryUpdate(Core.BatteryService.Last); // 显示时立即补最新数据
        DebugWindow.Activate();
        Native.WindowHelper.BringToFront(DebugWindow);
    }
}
