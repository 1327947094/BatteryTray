using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace BatteryTray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // —— 运行异常日志（用户要求）：任何线程的未处理异常都落盘 ——
        Core.RuntimeLog.Write($"=== 启动 v{typeof(Program).Assembly.GetName().Version} args=[{string.Join(' ', args)}] ===");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Core.RuntimeLog.WriteException("AppDomain未处理", e.ExceptionObject as Exception
                ?? new Exception(e.ExceptionObject?.ToString() ?? "未知异常"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Core.RuntimeLog.WriteException("Task未观察异常", e.Exception);
            e.SetObserved();
        };

        // --debug / --once：附加父进程控制台（失败则新建），否则保持无黑窗
        Native.ConsoleHelper.TryAttach(args);

        if (Array.IndexOf(args, "--once") >= 0)
        {
            int code = Commands.RunOnce();
            Environment.Exit(code);
        }

        if (Array.IndexOf(args, "--list-hid") >= 0)
        {
            Environment.Exit(Commands.ListHid());
        }

        int probeIdx = Array.IndexOf(args, "--probe");
        if (probeIdx >= 0)
        {
            string target = probeIdx + 1 < args.Length ? args[probeIdx + 1] : "";
            Environment.Exit(Commands.Probe(target));
        }

        int listenIdx = Array.IndexOf(args, "--listen");
        if (listenIdx >= 0)
        {
            string target = listenIdx + 1 < args.Length ? args[listenIdx + 1] : "";
            int seconds = listenIdx + 2 < args.Length && int.TryParse(args[listenIdx + 2], out int s) ? s : 15;
            Environment.Exit(Commands.Listen(target, seconds));
        }

        int iconIdx = Array.IndexOf(args, "--icon-preview");
        if (iconIdx >= 0)
        {
            // --icon-preview <percent|-1> <normal|charging|fast> <mouse|keyboard|headset> <out.png>
            string pct = iconIdx + 1 < args.Length ? args[iconIdx + 1] : "60";
            string charge = iconIdx + 2 < args.Length ? args[iconIdx + 2] : "normal";
            string key = iconIdx + 3 < args.Length ? args[iconIdx + 3] : "mouse";
            string outPath = iconIdx + 4 < args.Length ? args[iconIdx + 4] : "icon-preview.png";
            Environment.Exit(Commands.PreviewIcon(pct, charge, key, outPath));
        }

        // 单实例：命名 Mutex。已有实例 → 唤醒其面板后退出
        using var mutex = new System.Threading.Mutex(true, @"Local\BatteryTray_SingleInstance", out bool firstInstance);
        if (!firstInstance)
        {
            Native.TrayMessages.SignalExistingInstance();
            return;
        }

        RuntimeHelpers.Prepare();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });

        App.ShutdownNow(0);
        GC.KeepAlive(mutex);
    }
}
