using System.Runtime.InteropServices;
using System.Text;

namespace BatteryTray.Native;

/// <summary>
/// 控制台附着：--debug / --once 时输出到父控制台（失败则 AllocConsole）；平时保持无黑窗。
/// 注意：GUI 进程 AttachConsole 后 std handle 不会自动指向控制台，需要 CreateFile("CONOUT$")+SetStdHandle。
/// 若进程已有可用 stdout（继承的控制台 / 重定向管道），则绝不动它。
/// </summary>
public static class ConsoleHelper
{
    private const int ATTACH_PARENT_PROCESS = -1;
    private const int STD_OUTPUT_HANDLE = -11;
    private const int STD_ERROR_HANDLE = -12;
    private const uint FILE_TYPE_CHAR = 0x0002;
    private const uint FILE_TYPE_PIPE = 0x0003;
    private const uint FILE_TYPE_DISK = 0x0001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeHandleResult CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    private sealed class SafeHandleResult : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeHandleResult() : base(true) { }
        protected override bool ReleaseHandle() => true;
    }

    private static volatile bool _attached;
    public static bool DebugEnabled => _attached;
    private static bool _tried;

    /// <summary>按参数决定是否附着控制台：--debug 或 --once。</summary>
    public static void TryAttach(string[] args)
    {
        bool want = Array.IndexOf(args, "--debug") >= 0 || Array.IndexOf(args, "--once") >= 0
                    || Array.IndexOf(args, "--probe") >= 0;
        if (!want) return;
        Attach();
    }

    public static bool Attach()
    {
        if (_attached) return true;
        if (_tried && !_attached) return false;
        _tried = true;

        try
        {
            // 1) 已有可用 stdout（继承控制台或被重定向）→ 直接可用
            if (HasUsableStdOut())
            {
                _attached = true;
                return true;
            }

            // 2) 附加父进程控制台；失败则新建
            if (!AttachConsole(ATTACH_PARENT_PROCESS))
            {
                if (!AllocConsole()) return false;
            }

            // 3) 把 CONOUT$ 绑到标准句柄，并重建 Console.Out
            using var conout = CreateFileW("CONOUT$",
                KernelNative.GENERIC_READ | KernelNative.GENERIC_WRITE,
                KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
                IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
            if (!conout.IsInvalid)
            {
                SetStdHandle(STD_OUTPUT_HANDLE, conout.DangerousGetHandle());
                SetStdHandle(STD_ERROR_HANDLE, conout.DangerousGetHandle());
                var writer = new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true };
                Console.SetOut(writer);
                Console.SetError(writer);
            }

            _attached = GetConsoleWindow() != IntPtr.Zero || !conout.IsInvalid;
            return _attached;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasUsableStdOut()
    {
        IntPtr h = GetStdHandle(STD_OUTPUT_HANDLE);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) return false;
        uint type = GetFileType(h);
        return type is FILE_TYPE_CHAR or FILE_TYPE_PIPE or FILE_TYPE_DISK;
    }

    public static void WriteLine(string text)
    {
        // 无论是否附着控制台，都进运行日志（runtime.log）
        Core.RuntimeLog.Write(text);
        if (!_attached) return;
        try { Console.WriteLine(text); Console.Out.Flush(); }
        catch { /* 控制台已失效时忽略 */ }
    }

    /// <summary>
    /// 高频诊断日志（原始帧、布局 measure、每轮成功读数）：只在 --debug 附着控制台时输出，
    /// 不写 runtime.log，避免常驻运行时同步写盘放大延迟。
    /// </summary>
    public static void WriteDebug(string text)
    {
        if (!_attached) return;
        try { Console.WriteLine(text); Console.Out.Flush(); }
        catch { /* 控制台已失效时忽略 */ }
    }
}
