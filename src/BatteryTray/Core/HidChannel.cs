using System.Runtime.InteropServices;
using BatteryTray.Native;
using Microsoft.Win32.SafeHandles;

namespace BatteryTray.Core;

/// <summary>
/// HID 读写通道：独立的写句柄 + 独立的读句柄，均带 FILE_FLAG_OVERLAPPED；
/// NativeOverlapped 事件 + 超时 + CancelIoEx。绝不做“同一句柄阻塞读+并发写”。
/// </summary>
public sealed class HidChannel : IDisposable
{
    private readonly SafeFileHandle? _write;
    private readonly SafeFileHandle? _read;

    public string Path { get; }
    public ushort InputLength { get; }
    public ushort OutputLength { get; }

    public HidChannel(string path, ushort inputLength, ushort outputLength, bool needRead = true, bool needWrite = true)
    {
        Path = path;
        InputLength = inputLength;
        OutputLength = outputLength;

        if (needWrite)
        {
            _write = KernelNative.CreateFileW(path,
                KernelNative.GENERIC_READ | KernelNative.GENERIC_WRITE,
                KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
                IntPtr.Zero, KernelNative.OPEN_EXISTING, KernelNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (_write.IsInvalid) { _write.Dispose(); _write = null; }
        }
        if (needRead)
        {
            // 独立读句柄（坑1：读写分离）
            _read = KernelNative.CreateFileW(path,
                KernelNative.GENERIC_READ | KernelNative.GENERIC_WRITE,
                KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
                IntPtr.Zero, KernelNative.OPEN_EXISTING, KernelNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (_read.IsInvalid) { _read.Dispose(); _read = null; }
        }
    }

    public bool CanWrite => _write != null && !_write.IsInvalid;
    public bool CanRead => _read != null && !_read.IsInvalid;

    /// <summary>最近一次 IO 的 Win32 错误码（诊断用）。</summary>
    public int LastError { get; private set; }

    /// <summary>写一帧（超时返回 false）。buffer 会被复制并补齐到 OutputLength。</summary>
    public bool WriteTimeout(byte[] frame, int timeoutMs)
    {
        if (!CanWrite) { LastError = -1; return false; }
        var buf = new byte[OutputLength > 0 ? OutputLength : frame.Length];
        Array.Copy(frame, buf, Math.Min(frame.Length, buf.Length));

        return Transfer(_write!, buf, timeoutMs, write: true, out int count) && count == buf.Length;
    }

    /// <summary>最近一次 ReadTimeout 返回 null 的原因（诊断）：1=真超时 2=等待失败 3=GetOverlapped失败 4=零字节 5=句柄不可读 -1=未发生</summary>
    public int LastReadNullKind { get; private set; } = -1;

    /// <summary>读一帧（超时/失败返回 null）。最多读 InputLength 字节。</summary>
    public byte[]? ReadTimeout(int timeoutMs)
    {
        LastReadNullKind = -1;
        if (!CanRead) { LastReadNullKind = 5; return null; }
        int len = InputLength > 0 ? InputLength : 64;
        var buf = new byte[len];

        if (!Transfer(_read!, buf, timeoutMs, write: false, out int transferred)) return null;
        if (transferred == 0) { LastReadNullKind = 4; return null; }
        if (transferred < buf.Length) Array.Resize(ref buf, transferred);
        return buf;
    }

    private unsafe bool Transfer(SafeFileHandle handle, byte[] buffer, int timeoutMs, bool write, out int count)
    {
        count = 0;
        LastError = 0;
        using var evt = new ManualResetEvent(false);
        var operation = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };
        // 分别锁定读写句柄，避免 Dispose 在 I/O 完成前关闭句柄。
        lock (handle)
        fixed (byte* data = buffer)
        {
            bool done = write
                ? KernelNative.WriteFile(handle, data, (uint)buffer.Length, out _, &operation)
                : KernelNative.ReadFile(handle, data, (uint)buffer.Length, out _, &operation);
            if (!done)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 997) // ERROR_IO_PENDING
                {
                    LastError = error;
                    if (!write) LastReadNullKind = 2;
                    return false;
                }
                uint wait = KernelNative.WaitForSingleObject(evt.SafeWaitHandle, (uint)Math.Max(1, timeoutMs));
                if (wait != KernelNative.WAIT_OBJECT_0)
                {
                    bool timeout = wait == KernelNative.WAIT_TIMEOUT;
                    LastError = timeout ? 1460 : Marshal.GetLastWin32Error();
                    if (!write) LastReadNullKind = timeout ? 1 : 2;
                    // 取消仅发出请求。等待最终完成后才允许释放栈上的 OVERLAPPED、事件和固定缓冲区。
                    KernelNative.CancelIoEx(handle, (IntPtr)(&operation));
                    KernelNative.GetOverlappedResult(handle, &operation, out _, true);
                    return false;
                }
            }
            if (!KernelNative.GetOverlappedResult(handle, &operation, out uint transferred, true))
            {
                LastError = Marshal.GetLastWin32Error();
                if (!write) LastReadNullKind = 3;
                return false;
            }
            count = (int)transferred;
            return true;
        }
    }

    public void Dispose()
    {
        if (_read != null) lock (_read) _read.Dispose();
        if (_write != null) lock (_write) _write.Dispose();
    }
}
