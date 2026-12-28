using BatteryTray.Native;

namespace BatteryTray.Shell;

/// <summary>
/// 开机自启 = 启动 文件夹里的 .lnk（任务管理器→启动 可见可禁用）。
/// 只读取真实状态（File.Exists + GetPath 核对），绝不替用户“自动纠正”：
/// 同名 lnk 指向别处或目标不明时，启用不覆盖、禁用不删除。
/// </summary>
public static class AutostartManager
{
    private const string LinkFileName = "电量托盘.lnk";

    public static string StartupFolder =>
        Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    public static string LinkPath => Path.Combine(StartupFolder, LinkFileName);

    public static string? ExePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BatteryTray.exe");

    /// <summary>lnk 目标是否确认为本程序；目标不明（读不到）返回 false。</summary>
    private static bool TargetIsSelf()
    {
        string? target = ShellLinkCom.GetTarget(LinkPath);
        string? exe = ExePath;
        if (string.IsNullOrEmpty(target) || exe == null) return false;
        return string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读取当前真实状态：lnk 存在且目标指向本程序。</summary>
    public static bool IsEnabled()
    {
        try
        {
            return File.Exists(LinkPath) && TargetIsSelf();
        }
        catch
        {
            return false; // 目标不明 → 不当作自启，也不动它
        }
    }

    /// <summary>用户勾选/取消：只在用户显式操作时创建/删除。</summary>
    public static void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (File.Exists(LinkPath))
            {
                if (TargetIsSelf()) return;
                // 同名 lnk 指向别处/目标不明：不覆盖，报错让用户处理
                throw new InvalidOperationException(
                    $"启动文件夹已有同名快捷方式且不指向本程序，未覆盖：{LinkPath}");
            }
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
            // 仅当这确实是我们创建的 lnk（目标确认是本程序）才删除
            if (File.Exists(LinkPath) && TargetIsSelf())
                File.Delete(LinkPath);
        }
    }
}
