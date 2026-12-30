using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BatteryTray.Native;

/// <summary>kernel32：文件/事件/重叠 IO/符号链接/硬链接/junction。</summary>
public static class KernelNative
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint WAIT_TIMEOUT = 0x00000102;
    public const uint WAIT_FAILED = 0xFFFFFFFF;

    public const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    public const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;

    public const uint SYMBOLIC_LINK_FLAG_FILE = 0x0;
    public const uint SYMBOLIC_LINK_FLAG_DIRECTORY = 0x1;
    public const uint SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE = 0x2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern unsafe bool ReadFile(
        SafeFileHandle hFile, byte* lpBuffer, uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead, System.Threading.NativeOverlapped* lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern unsafe bool WriteFile(
        SafeFileHandle hFile, byte* lpBuffer, uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten, System.Threading.NativeOverlapped* lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern unsafe bool GetOverlappedResult(
        SafeFileHandle hFile, System.Threading.NativeOverlapped* lpOverlapped,
        out uint lpNumberOfBytesTransferred, bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeWaitHandle CreateEventW(
        IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(SafeWaitHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateFileW_Int(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle_Int(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode, byte[] lpInBuffer, uint nInBufferSize,
        byte[]? lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    // CreateSymbolicLinkW 返回 BOOLEAN（1字节），按4字节 BOOL 封送会把失败读成假成功
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool CreateSymbolicLinkW(
        string lpSymlinkFileName, string lpTargetFileName, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateDirectoryW(string lpPathName, IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint GetFileAttributesW(string lpFileName);

    public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

    /// <summary>读 REPARSE_POINT 目标（junction/symlink 的 print name），用于校验已有链接。</summary>
    public static string? GetLinkTarget(string path)
    {
        // 简化：用 PowerShell 风格 Get-Item 不行（零依赖），这里用 DeviceIoControl FSCTL_GET_REPARSE_POINT
        const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
        SafeFileHandle h = CreateFileW(path, 0 /* 只读属性 */,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid) return null;
        try
        {
            var buf = new byte[16 * 1024];
            if (!DeviceIoControl(h, FSCTL_GET_REPARSE_POINT, Array.Empty<byte>(), 0, buf, (uint)buf.Length, out _, IntPtr.Zero))
                return null;
            uint tag = BitConverter.ToUInt32(buf, 0);
            if (tag == IO_REPARSE_TAG_MOUNT_POINT || tag == 0xA000000C /* SYMLINK */)
            {
                // 跳过 8 字节头 + 4×2 字节 offset/length → PathBuffer 在偏移 16
                int printNameOffset = BitConverter.ToUInt16(buf, 8 + 6);
                int printNameLength = BitConverter.ToUInt16(buf, 8 + 8);
                int baseOff = 16 + printNameOffset;
                return Encoding.Unicode.GetString(buf, baseOff, printNameLength);
            }
            return null;
        }
        catch { return null; }
        finally { h.Dispose(); }
    }
}
