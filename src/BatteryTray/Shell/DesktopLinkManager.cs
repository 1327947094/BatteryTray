using BatteryTray.Native;

namespace BatteryTray.Shell;

/// <summary>
/// 桌面入口（只放链接，不复制文件）：
/// 目录 → 项目目录（真符号链接 → junction 兜底）；文件 → 启动程序（符号链接 → 硬链接 → .lnk 兜底）。
/// </summary>
public static class DesktopLinkManager
{
    /// <summary>项目目录（编译期烙进程序，供目录链接指向）。</summary>
    public const string ProjectDir = @"D:\workProject\2.4G";

    public static string DirLinkPath => Path.Combine(GetDesktop(), "2.4G项目");

    public static string FileLinkPath
    {
        get
        {
            string exe = AutostartManager.ExePath ?? "BatteryTray.exe";
            return Path.Combine(GetDesktop(), Path.GetFileNameWithoutExtension(exe) + ".exe");
        }
    }

    private static string GetDesktop()
        => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>幂等：缺失则创建；存在但目标不对则重建。不删任何非链接文件。</summary>
    public static void EnsureLinks()
    {
        try
        {
            Native.ConsoleHelper.WriteLine($"[links] desktop={GetDesktop()}");
            // 1) 目录链接 → 项目目录
            bool dirOk = EnsureDirLink(DirLinkPath, ProjectDir);
            Native.ConsoleHelper.WriteLine($"[links] dir link {DirLinkPath} => {dirOk}");
            // 2) 文件链接 → 启动程序
            string? exe = AutostartManager.ExePath;
            if (exe != null && File.Exists(exe))
            {
                bool fileOk = EnsureFileLink(FileLinkPath, exe);
                Native.ConsoleHelper.WriteLine($"[links] file link {FileLinkPath} => {fileOk}");
            }
            else
            {
                Native.ConsoleHelper.WriteLine($"[links] exe missing: {exe}");
            }
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"[desktop-links] {ex}");
        }
    }

    private static bool EnsureDirLink(string linkPath, string target)
    {
        if (!Directory.Exists(target)) { Native.ConsoleHelper.WriteLine("[links] target dir missing"); return false; }
        bool exists = Directory.Exists(linkPath) || File.Exists(linkPath);
        if (exists)
        {
            string? current = KernelNative.GetLinkTarget(linkPath);
            if (current != null &&
                string.Equals(Path.TrimEndingDirectorySeparator(current),
                              Path.TrimEndingDirectorySeparator(target),
                              StringComparison.OrdinalIgnoreCase))
                return true; // 已指向正确目标
            // 目标不对：只在确认是链接（reparse）时重建，绝不动真实文件夹
            if (IsReparsePoint(linkPath))
                LinkFactory.SafeDelete(linkPath);
            else
                return false; // 用户桌面上有同名真实文件夹 → 不碰
        }
        return LinkFactory.CreateOrReplace(linkPath, target, LinkFactory.LinkKind.Directory);
    }

    private static bool EnsureFileLink(string linkPath, string target)
    {
        bool exists = File.Exists(linkPath) || File.Exists(linkPath + ".lnk");
        if (exists)
        {
            string existing = File.Exists(linkPath) ? linkPath : linkPath + ".lnk";
            string? current = existing.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                ? ShellLinkCom.GetTarget(existing)
                : KernelNative.GetLinkTarget(existing);
            if (current != null &&
                string.Equals(Path.GetFullPath(current), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                return true;
            if (IsReparsePoint(existing) || existing.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                LinkFactory.SafeDelete(existing);
            else
                return false; // 桌面上已有同名真实文件 → 不碰
        }
        return LinkFactory.CreateOrReplace(linkPath, target, LinkFactory.LinkKind.File);
    }

    private static bool IsReparsePoint(string path)
    {
        uint attr = KernelNative.GetFileAttributesW(path);
        if (attr == KernelNative.INVALID_FILE_ATTRIBUTES) return false;
        return (attr & 0x400) != 0; // FILE_ATTRIBUTE_REPARSE_POINT
    }
}
