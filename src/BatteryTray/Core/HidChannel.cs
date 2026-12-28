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

        using var evt = new ManualResetEvent(false);
        var no = new System.Threading.NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        bool ok = KernelNative.WriteFile(_write!, buf, (uint)buf.Length, out _, ref no);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 997 /* ERROR_IO_PENDING */) { LastError = err; return false; }
        }

        uint wait = KernelNative.WaitForSingleObject(evt.SafeWaitHandle, (uint)Math.Max(1, timeoutMs));
        if (wait == KernelNative.WAIT_TIMEOUT)
        {
            KernelNative.CancelIoEx(_write!, IntPtr.Zero);
            // 关键收尾：等被取消的 IRP 真正完成后再释放事件句柄。
            // 否则迟到的完成包会写入已回收复用的 HANDLE 值 → 句柄污染，运行几分钟后进程随机崩溃。
            try { KernelNative.WaitForSingleObject(evt.SafeWaitHandle, 1000); } catch { }
            try { KernelNative.GetOverlappedResult(_write!, ref no, out _, false); } catch { }
            LastError = 1460; // ERROR_TIMEOUT
            return false;
        }
        if (wait != KernelNative.WAIT_OBJECT_0) { LastError = Marshal.GetLastWin32Error(); return false; }
        if (!KernelNative.GetOverlappedResult(_write!, ref no, out _, false))
        {
            LastError = Marshal.GetLastWin32Error();
            return false;
        }
        LastError = 0;
        return true;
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

        using var evt = new ManualResetEvent(false);
        var no = new System.Threading.NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        bool ok = KernelNative.ReadFile(_read!, buf, (uint)len, out _, ref no);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 997) { LastReadNullKind = 2; return null; }
        }

        uint wait = KernelNative.WaitForSingleObject(evt.SafeWaitHandle, (uint)Math.Max(1, timeoutMs));
        if (wait == KernelNative.WAIT_TIMEOUT)
        {
            KernelNative.CancelIoEx(_read!, IntPtr.Zero);
            // 关键收尾：等被取消的 IRP 真正完成后再释放事件句柄（防句柄回收竞态 → 进程随机崩溃）
            try { KernelNative.WaitForSingleObject(evt.SafeWaitHandle, 1000); } catch { }
            try { KernelNative.GetOverlappedResult(_read!, ref no, out _, false); } catch { }
            LastError = 1460; // ERROR_TIMEOUT
            LastReadNullKind = 1;
            return null;
        }
        if (wait != KernelNative.WAIT_OBJECT_0) { LastReadNullKind = 2; return null; }
        if (!KernelNative.GetOverlappedResult(_read!, ref no, out uint transferred, false))
        {
            LastReadNullKind = 3;
            return null;
        }
        if (transferred == 0) { LastReadNullKind = 4; return null; }
        if (transferred < buf.Length) Array.Resize(ref buf, (int)transferred);
        return buf;
    }

    public void Dispose()
    {
        try { _read?.Dispose(); } catch { }
        try { _write?.Dispose(); } catch { }
    }
}
