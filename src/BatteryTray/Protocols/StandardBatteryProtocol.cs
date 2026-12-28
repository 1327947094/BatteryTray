using System.Runtime.InteropServices;
using BatteryTray.Core;
using BatteryTray.Native;

namespace BatteryTray.Protocols;

/// <summary>
/// 兜底：标准 HID 电量字段（Generic Device Controls 0x0006/0x0020 Battery Strength）。
/// 先试 Feature Report（系统独占设备用 access=0 打开），再试 Input Report。
/// </summary>
public sealed class StandardBatteryProtocol : IProtocol
{
    public string Name => "标准 HID 电量";

    private const ushort BatteryUsagePage = 0x06;
    private const ushort BatteryUsage = 0x20;

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => iface.InputReportByteLength > 0 || iface.FeatureReportByteLength > 0;

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        // 1) Feature Report（报告 ID 0~3 探测）
        if (iface.FeatureReportByteLength > 0)
        {
            int? pct = TryFeature(iface);
            if (pct.HasValue) return Make(spec, pct.Value);
        }

        // 2) Input Report（需要可读句柄；系统独占设备读不了就跳过）
        if (iface.InputReportByteLength > 0 && !iface.IsSystemExclusiveTopLevel)
        {
            int? pct = TryInput(iface, spec.RequestTimeoutMs);
            if (pct.HasValue) return Make(spec, pct.Value);
        }
        return null;
    }

    private static int? TryFeature(HidInterfaceInfo iface)
    {
        // access=0 打开即可读 Feature（系统独占顶层集合也允许）
        using var h = KernelNative.CreateFileW(iface.DevicePath, 0,
            KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (!HidNative.HidD_GetPreparsedData(h, out IntPtr preparsed)) return null;
        try
        {
            int featLen = iface.FeatureReportByteLength;
            for (int reportId = 0; reportId <= 3; reportId++)
            {
                var buf = new byte[featLen];
                buf[0] = (byte)reportId;
                if (!HidNative.HidD_GetFeature(h, buf, (uint)featLen)) continue;
                uint status = HidNative.HidP_GetUsageValue(HidNative.HidPReportType.Feature,
                    BatteryUsagePage, BatteryUsage, 0, preparsed, buf, (uint)buf.Length, out uint value);
                if (status == HidNative.HIDP_STATUS_SUCCESS && value <= 100)
                    return (int)value;
            }
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
        return null;
    }

    private static int? TryInput(HidInterfaceInfo iface, int timeoutMs)
    {
        using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength,
            needRead: true, needWrite: false);
        if (!ch.CanRead) return null;
        byte[]? resp = ch.ReadTimeout(Math.Min(timeoutMs, 400));
        if (resp == null) return null;

        using var h = KernelNative.CreateFileW(iface.DevicePath, 0,
            KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (!HidNative.HidD_GetPreparsedData(h, out IntPtr preparsed)) return null;
        try
        {
            uint status = HidNative.HidP_GetUsageValue(HidNative.HidPReportType.Input,
                BatteryUsagePage, BatteryUsage, 0, preparsed, resp, (uint)resp.Length, out uint value);
            if (status == HidNative.HIDP_STATUS_SUCCESS && value <= 100) return (int)value;
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
        return null;
    }

    private static BatteryReading Make(DeviceSpec spec, int pct) => new()
    {
        Key = spec.Key,
        DisplayName = spec.DisplayName,
        Percent = pct,
        Source = "标准 HID 电量",
        UpdatedAt = DateTimeOffset.Now,
    };
}
