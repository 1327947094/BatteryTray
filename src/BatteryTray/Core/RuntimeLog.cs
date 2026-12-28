namespace BatteryTray.Core;

/// <summary>
/// 运行日志（用户要求的异常日志）：
/// 写应用程序目录（exe 所在目录）下的 runtime.log；
/// 若应用目录不可写（如装进 Program Files），自动回落到 %LOCALAPPDATA%\BatteryTray\。
/// 线程安全；超 512KB 轮转为 .old；写失败静默（日志不能拖垮应用）。
/// </summary>
public static class RuntimeLog
{
    private static readonly object Gate = new();
    private static string? _dir;
    private static bool _fallbackUsed;

    // 单文件发布时 BaseDirectory=解压目录；统一用 AppPaths.Dir（exe 所在目录）
    private static string Dir => _dir ??= AppPaths.Dir;

    private static string FilePath => Path.Combine(Dir, "runtime.log");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                WriteCore(line);
            }
        }
        catch
        {
            try
            {
                // 应用目录写失败 → 回落到 LocalAppData（仅一次）
                lock (Gate)
                {
                    if (!_fallbackUsed)
                    {
                        _fallbackUsed = true;
                        _dir = SettingsStore.DirectoryPath;
                        WriteCore($"[日志] 应用目录不可写，改写 {_dir}");
                        WriteCore(line);
                    }
                }
            }
            catch { /* 日志失败绝不影响应用 */ }
        }
    }

    private static void WriteCore(string line)
    {
        Directory.CreateDirectory(Dir);
        var fi = new FileInfo(FilePath);
        if (fi.Exists && fi.Length > 512 * 1024)
            File.Move(FilePath, FilePath + ".old", overwrite: true);
        File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}{Environment.NewLine}");
    }

    public static void WriteException(string context, Exception ex)
        => Write($"[{context}] {ex.GetType().Name}: {ex.Message}\r\n{ex.StackTrace}");
}
