using BatteryTray.Core;
using BatteryTray.Native;

namespace BatteryTray.Protocols;

/// <summary>
/// 兜底：罗技 HID++ 2.0（特性 0x1000 root → 0x1004 电量状态 / 0x1001 电量余量）。
/// best-effort：短报文 8 字节（Report ID 0x10），只对 VID 046D 生效。
/// </summary>
public sealed class HidppProtocol : IProtocol
{
    public string Name => "罗技 HID++ 2.0";

    private const byte ReportIdShort = 0x10;
    private const byte DeviceIndexReceiver = 0xFF;
    private const ushort FeatureRoot = 0x0001;
    private const ushort FeatureBatteryStatus = 0x1004;
    private const ushort FeatureBatteryLevel = 0x1001;

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => iface.VendorId == 0x046D && iface.OutputReportByteLength >= 7 && iface.InputReportByteLength >= 7;

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
        if (!ch.CanRead || !ch.CanWrite) return null;

        byte devIdx = DeviceIndexReceiver;
        foreach (ushort featureId in new[] { FeatureBatteryStatus, FeatureBatteryLevel })
        {
            // root 0x0001 function 0 getFeature(featureId)
            byte[] rootReq = BuildShort(devIdx, featureIndex: 0x01, function: 0x00,
                (byte)(featureId & 0xFF), (byte)(featureId >> 8), 0x00, 0x00);
            if (!ch.WriteTimeout(rootReq, 300)) continue;
            byte[]? rootResp = ch.ReadTimeout(Math.Min(spec.RequestTimeoutMs, 600));
            if (rootResp == null || rootResp.Length < 8) continue;

            byte featIdx = rootResp[2];
            if (rootResp[1] == 0xFF) devIdx = rootResp[1];
            if (rootResp[2] == 0x01 /* 还是 root，说明特性不存在 */) continue;

            // 查询特性本体
            byte[] req = BuildShort(devIdx, featIdx, 0x00, 0x00, 0x00, 0x00, 0x00);
            if (!ch.WriteTimeout(req, 300)) continue;
            byte[]? resp = ch.ReadTimeout(Math.Min(spec.RequestTimeoutMs, 600));
            if (resp == null || resp.Length < 8) continue;

            int? pct = featureId switch
            {
                FeatureBatteryStatus => ParseBatteryStatus(resp),
                FeatureBatteryLevel => ParseBatteryLevel(resp),
                _ => null,
            };
            if (pct.HasValue)
            {
                return new BatteryReading
                {
                    Key = spec.Key,
                    DisplayName = spec.DisplayName,
                    Percent = pct.Value,
                    Source = Name,
                    UpdatedAt = DateTimeOffset.Now,
                };
            }
        }
        return null;
    }

    private static byte[] BuildShort(byte devIdx, byte featureIndex, byte function,
        byte p0, byte p1, byte p2, byte p3)
    {
        // 有 Report ID 的接口首字节为 0x10；无 ID 的接口也按同样 8 字节写（full output 长度由通道补齐）
        return new byte[] { ReportIdShort, devIdx, featureIndex, function, p0, p1, p2, p3 };
    }

    private static int? ParseBatteryStatus(byte[] resp)
    {
        // params: [0]=discharging/charging/full/external [1]=percent
        if (resp[4] != 0) return null; // 0 = discharged（电量百分比有效）
        int pct = resp[5];
        return pct is > 0 and <= 100 ? pct : null;
    }

    private static int? ParseBatteryLevel(byte[] resp)
    {
        int pct = resp[4];
        return pct is > 0 and <= 100 ? pct : null;
    }
}
