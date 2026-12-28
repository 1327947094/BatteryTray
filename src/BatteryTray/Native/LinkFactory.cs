using System.Runtime.InteropServices;
using System.Text;

namespace BatteryTray.Native;

/// <summary>
/// 桌面链接工厂：目录优先真符号链接（CreateSymbolicLinkW）→ 降级 junction；
/// 文件优先符号链接 → 降级硬链接（CreateHardLinkW）→ 跨卷再降级 .lnk。
/// </summary>
public static class LinkFactory
{
    public enum LinkKind { Directory, File }

    public static bool CreateOrReplace(string linkPath, string targetPath, LinkKind kind)
    {
        try { if (File.Exists(linkPath) || Directory.Exists(linkPath)) SafeDelete(linkPath); }
        catch (Exception ex) { Native.ConsoleHelper.WriteLine($"[links] 删除旧项失败: {ex.Message}"); }

        // 1) 符号链接（文件夹/文件通用）
        if (TrySymbolicLink(linkPath, targetPath, kind))
        {
            Native.ConsoleHelper.WriteLine("[links] symlink OK");
            return true;
        }
        Native.ConsoleHelper.WriteLine($"[links] symlink 失败 err={Marshal.GetLastWin32Error()}");

        // 2) 目录 → junction；文件 → 硬链接
        if (kind == LinkKind.Directory)
        {
            if (TryJunction(linkPath, targetPath))
            {
                Native.ConsoleHelper.WriteLine("[links] junction OK");
                return true;
            }
            Native.ConsoleHelper.WriteLine($"[links] junction 失败 err={Marshal.GetLastWin32Error()}");
        }
        else
        {
            if (TryHardLink(linkPath, targetPath))
            {
                Native.ConsoleHelper.WriteLine("[links] hardlink OK");
                return true;
            }
            Native.ConsoleHelper.WriteLine($"[links] hardlink 失败 err={Marshal.GetLastWin32Error()}");
        }

        // 3) 最后兜底（文件）：普通 .lnk，保证“桌面有入口”
        if (kind == LinkKind.File)
        {
            try
            {
                string lnkPath = linkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? linkPath : linkPath + ".lnk";
                ShellLinkCom.Create(lnkPath, targetPath, workingDir: Path.GetDirectoryName(targetPath));
                Native.ConsoleHelper.WriteLine($"[links] lnk OK: {lnkPath}");
                return true;
            }
            catch (Exception ex)
            {
                Native.ConsoleHelper.WriteLine($"[links] lnk 失败: {ex.Message}");
                return false;
            }
        }
        return false;
    }

    public static void SafeDelete(string path)
    {
        uint attr = KernelNative.GetFileAttributesW(path);
        if (attr == KernelNative.INVALID_FILE_ATTRIBUTES) return;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        if ((attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || (attr & 0x10) != 0 /* DIRECTORY */)
        {
            // 目录链接：rmdir 不删目标（对 junction/symlink 生效）
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c rmdir \"{path}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
            if (!Directory.Exists(path) && !File.Exists(path)) return;
        }
        if (File.Exists(path)) File.Delete(path);
        else if (Directory.Exists(path)) Directory.Delete(path, false);
    }

    private static bool TrySymbolicLink(string linkPath, string targetPath, LinkKind kind)
    {
        uint flags = kind == LinkKind.Directory
            ? KernelNative.SYMBOLIC_LINK_FLAG_DIRECTORY | KernelNative.SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE
            : KernelNative.SYMBOLIC_LINK_FLAG_FILE | KernelNative.SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE;
        if (KernelNative.CreateSymbolicLinkW(linkPath, targetPath, flags)) return true;
        // 无开发者模式时去掉 ALLOW 重试（管理员下可用）
        flags = kind == LinkKind.Directory
            ? KernelNative.SYMBOLIC_LINK_FLAG_DIRECTORY
            : KernelNative.SYMBOLIC_LINK_FLAG_FILE;
        return KernelNative.CreateSymbolicLinkW(linkPath, targetPath, flags);
    }

    private static bool TryHardLink(string linkPath, string targetPath)
    {
        try
        {
            if (!File.Exists(targetPath)) return false;
            return KernelNative.CreateHardLinkW(linkPath, targetPath, IntPtr.Zero);
        }
        catch { return false; }
    }

    /// <summary>junction = CreateDirectory + FSCTL_SET_REPARSE_POINT（挂载点重解析）。</summary>
    private static bool TryJunction(string linkPath, string targetPath)
    {
        try
        {
            if (!Directory.Exists(targetPath)) return false;
            if (!KernelNative.CreateDirectoryW(linkPath, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 183 /* ERROR_ALREADY_EXISTS */) return false;
            }

            using var h = KernelNative.CreateFileW(linkPath,
                KernelNative.GENERIC_WRITE,
                KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
                IntPtr.Zero, KernelNative.OPEN_EXISTING,
                KernelNative.FILE_FLAG_BACKUP_SEMANTICS | KernelNative.FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);
            if (h.IsInvalid) return false;

            string sub = @"\??\" + targetPath.TrimEnd('\\');
            string print = targetPath.TrimEnd('\\');
            byte[] subB = Encoding.Unicode.GetBytes(sub);
            byte[] printB = Encoding.Unicode.GetBytes(print);

            int pathBufferLen = subB.Length + 2 + printB.Length + 2;
            int reparseDataLen = 8 + pathBufferLen;          // 4×USHORT + PathBuffer
            int total = 8 + reparseDataLen;                  // Tag+Len+Reserved + 数据
            var buf = new byte[total];

            BitConverter.GetBytes(KernelNative.IO_REPARSE_TAG_MOUNT_POINT).CopyTo(buf, 0);
            BitConverter.GetBytes((ushort)reparseDataLen).CopyTo(buf, 4);
            BitConverter.GetBytes((ushort)0).CopyTo(buf, 6); // Reserved
            BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);       // SubstituteNameOffset
            BitConverter.GetBytes((ushort)subB.Length).CopyTo(buf, 10);
            BitConverter.GetBytes((ushort)(subB.Length + 2)).CopyTo(buf, 12); // PrintNameOffset
            BitConverter.GetBytes((ushort)printB.Length).CopyTo(buf, 14);
            subB.CopyTo(buf, 16);
            printB.CopyTo(buf, 16 + subB.Length + 2);

            return KernelNative.DeviceIoControl(h, KernelNative.FSCTL_SET_REPARSE_POINT,
                buf, (uint)buf.Length, null, 0, out _, IntPtr.Zero);
        }
        catch { return false; }
    }
}
