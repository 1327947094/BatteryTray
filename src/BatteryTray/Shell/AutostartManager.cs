using System.Runtime.InteropServices;
using BatteryTray.Native;

namespace BatteryTray.Shell;

/// <summary>
/// 开机自启 = 启动 文件夹里的 .lnk（任务管理器→启动 可见可禁用）。
/// 只读取真实状态（File.Exists + GetPath 核对），绝不替用户“自动纠正”。
/// </summary>
public static class AutostartManager
{
    private const string LinkFileName = "电量托盘.lnk";

    public static string LinkPath =>
        Path.Combine(GetFolder(ShellNative.CSIDL_STARTUP), LinkFileName);

    public static string? ExePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BatteryTray.exe");

    private static string GetFolder(int csidl)
    {
        var buf = new char[520];
        if (ShellNative.SHGetFolderPathW(IntPtr.Zero, csidl, IntPtr.Zero, ShellNative.SHGFP_TYPE_CURRENT, buf) != 0)
            return Environment.GetFolderPath(csidl == ShellNative.CSIDL_STARTUP
                ? Environment.SpecialFolder.Startup
                : Environment.SpecialFolder.DesktopDirectory);
        return new string(buf).TrimEnd('\0');
    }

    public static string StartupFolder => GetFolder(ShellNative.CSIDL_STARTUP);

    /// <summary>读取当前真实状态：lnk 存在且目标指向本程序。</summary>
    public static bool IsEnabled()
    {
        try
        {
            if (!File.Exists(LinkPath)) return false;
            // 核对目标，避免把别的同名 lnk 当成自启项（也绝不因此删除它）
            string? target = ShellLinkCom.GetTarget(LinkPath);
            if (string.IsNullOrEmpty(target)) return true; // 读不到目标但文件存在 → 尊重现状
            string? exe = ExePath;
            if (exe == null) return true;
            return string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return File.Exists(LinkPath);
        }
    }

    /// <summary>用户勾选/取消：只在用户显式操作时创建/删除。</summary>
    public static void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (IsEnabled() && File.Exists(LinkPath)) return;
            Directory.CreateDirectory(StartupFolder);
            ShellLinkCom.Create(
                LinkPath,
                ExePath!,
                arguments: "",
                workingDir: Path.GetDirectoryName(ExePath),
                description: "无线外设电量托盘",
                iconPath: ExePath);
        }
        else
        {
            // 仅当这确实是我们创建的 lnk（目标是本程序）才删除
            if (!File.Exists(LinkPath)) return;
            string? target = ShellLinkCom.GetTarget(LinkPath);
            string exe = ExePath ?? "";
            if (target == null ||
                string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(LinkPath);
            }
        }
    }
}
