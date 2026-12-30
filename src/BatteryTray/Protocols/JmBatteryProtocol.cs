using System.Runtime.InteropServices;
using BatteryTray.Core;
using BatteryTray.Native;

namespace BatteryTray.Protocols;

/// <summary>
/// 匠盟（JM）固件电量协议 —— EM901（260D:1074，FwType=2，ReportId 0x08/16 字节）。
/// 发送：SetFeature(FF02, 17B) = [08][cmd][00×14][cksum]，cksum=(0x55-Σ[0..15])&0xFF；
///   cmd 0x03=检活（回复 Data[5]==1 表示在线），0x04=电量。
/// 回复：FF01 输入报告（17B）= [id][cmd][00][00][00][02][Level][Status]…[cksum]；
///   Level=字节[6]（%），Status=字节[7]（0正常/1普通充/2快充），末字节同校验和。
/// 匹配规则同官方 js GetReport：payload[0]==请求 cmd。
/// 来源：dr.dareu.com/js/device/jmdevice.js（JmHidDevice.CommandProcess/GetBatteryStatus/CheckSum）。
/// </summary>
public sealed class JmBatteryProtocol : IProtocol
{
    public string Name => "匠盟 JM 协议";

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => spec.Key == "mouse"
           && iface.VendorId == 0x260D
           && iface.UsagePage == 0xFF02
           && iface.FeatureReportByteLength == 17;

    private static byte CheckSum(byte[] buf17)
    {
        int sum = 0;
        for (int i = 0; i < 16; i++) sum += buf17[i];
        return (byte)((0x155 - sum) & 0xFF); // (0x55 - sum) & 0xFF 的等价写法
    }

    private static byte[] BuildFrame(byte cmd)
    {
        var buf = new byte[17];
        buf[0] = 0x08; // ReportId
        buf[1] = cmd;
        buf[16] = CheckSum(buf);
        return buf;
    }

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
        => TryRead(spec, iface, Array.Empty<HidInterfaceInfo>());

    public BatteryReading? TryRead(
        DeviceSpec spec, HidInterfaceInfo iface, IReadOnlyList<HidInterfaceInfo> allInterfaces)
    {
        // 回复通道：FF01 / in17（同设备的另一个集合），复用本轮接口列表，不再二次枚举
        var ff01 = allInterfaces.FirstOrDefault(i =>
            i.VendorId == iface.VendorId && i.ProductId == iface.ProductId &&
            i.UsagePage == 0xFF01 && i.InputReportByteLength >= 17);
        if (ff01 == null)
        {
            Native.ConsoleHelper.WriteLine("[jm] 找不到 FF01 回复通道");
            return null;
        }

        using var fh = OpenFeature(iface);
        if (fh == null)
        {
            Native.ConsoleHelper.WriteLine("[jm] FF02 特征句柄打开失败");
            return null;
        }

        using var readCh = new HidChannel(ff01.DevicePath, ff01.InputReportByteLength, ff01.OutputReportByteLength,
            needRead: true, needWrite: false);
        if (!readCh.CanRead) return null;

        // 1) 先检活（cmd 0x03）；Send 失败说明通道不可用，中止本轮
        if (!Send(fh, 0x03)) return null;
        _ = ReadMatch(readCh, 0x03, 400);

        // 2) 电量（cmd 0x04），最多3轮
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (!Send(fh, 0x04)) return null;
            byte[]? resp = ReadMatch(readCh, 0x04, 600);
            if (resp == null) continue;

            int level = resp[6];
            int status = resp[7];
            if (Native.ConsoleHelper.DebugEnabled)
                Native.ConsoleHelper.WriteDebug($"[jm] battery resp={Convert.ToHexString(resp)} level={level} status={status}");
            if (level <= 100)
            {
                return new BatteryReading
                {
                    Key = spec.Key,
                    DisplayName = spec.DisplayName,
                    Percent = level,
                    Source = Name,
                    Charge = MapStatus(status),
                    UpdatedAt = DateTimeOffset.Now,
                };
            }
        }
        return null;
    }

    /// <summary>状态字节 → 充电状态（官方 js：0正常 1普通充电 2快充 ≥3错误）。</summary>
    internal static ChargeState MapStatus(int status) => status switch
    {
        0 => ChargeState.Normal,
        1 => ChargeState.Charging,
        2 => ChargeState.FastCharging,
        _ => ChargeState.Unknown,
    };

    private static bool Send(Microsoft.Win32.SafeHandles.SafeFileHandle fh, byte cmd)
    {
        var frame = BuildFrame(cmd);
        if (HidNative.HidD_SetFeature(fh, frame, 17)) return true;
        Native.ConsoleHelper.WriteLine($"[jm] SetFeature(cmd={cmd:X2}) 失败");
        return false;
    }

    /// <summary>读 FF01 直到出现 payload[0]==cmd 的帧（官方 GetReport 语义，≤6×20ms 起步，这里放宽）。</summary>
    private static byte[]? ReadMatch(HidChannel ch, byte cmd, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var resp = ch.ReadTimeout(150);
            if (resp == null) continue;
            if (resp.Length < 17) continue;
            if (resp[0] != 0x08) continue; // ReportId
            if (resp[1] != cmd) continue; // [0]=input report id，[1]=cmd 回显
            // 校验和：末字节 = (0x55 - Σ[0..15]) & 0xFF；不符丢弃该帧继续等
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += resp[i];
            byte ck = (byte)((0x155 - sum) & 0xFF);
            if (resp[16] != ck)
            {
                Native.ConsoleHelper.WriteLine($"[jm] 校验和不匹配 {resp[16]:X2}!={ck:X2}，丢弃该帧");
                continue;
            }
            return resp;
        }
        return null;
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle? OpenFeature(HidInterfaceInfo iface)
    {
        foreach (uint access in new[] { KernelNative.GENERIC_READ | KernelNative.GENERIC_WRITE, 0u })
        {
            var h = KernelNative.CreateFileW(iface.DevicePath, access,
                KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
                IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            h.Dispose();
        }
        return null;
    }
}
