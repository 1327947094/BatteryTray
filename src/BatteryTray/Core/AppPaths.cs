namespace BatteryTray.Core;

/// <summary>应用目录解析（单文件安全）：exe 所在目录。
/// 单文件发布时 AppContext.BaseDirectory 指向 %TEMP%\.net 解压目录，必须用 ProcessPath。</summary>
public static class AppPaths
{
    private static string? _dir;

    public static string LocalDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryTray");

    public static string Dir =>
        _dir ??= Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory)
                  ?? AppContext.BaseDirectory;
}
