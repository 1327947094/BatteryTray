using BatteryTray.Core;

namespace BatteryTray.Protocols;

/// <summary>
/// ATK / VXE 鼠标（Nordic 方案）：
/// usage page 0xFF05，输入/输出 64 字节，Report ID 0x08，无 Feature。
/// 请求：08 7D 72 02 00 01 07 01 00…（共 64）
/// 校验：帧头 resp[0]==0x08（Report ID）、resp[1]==0x72 且 resp[5]==0x07，电量 = resp[7]。
/// </summary>
public sealed class NordicAtkProtocol : IProtocol
{
    public string Name => "Nordic ATK 协议";

    private static readonly byte[] Request = new byte[64]
    {
        0x08, 0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    };

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
    {
        if (iface.UsagePage != 0xFF05) return false;
        if (iface.OutputReportByteLength < 64 || iface.InputReportByteLength < 8) return false;
        // 鼠标走本协议；其他设备只有厂商表里点了名才尝试
        return spec.Key == "mouse";
    }

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
        if (!ch.CanRead || !ch.CanWrite) return null;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(80); // 仅在重试之间短暂等待（唤醒窗口）
            if (!ch.WriteTimeout(Request, 300)) continue;

            byte[]? resp = ch.ReadTimeout(spec.RequestTimeoutMs);
            if (resp == null || resp.Length < 8) continue;
            if (resp[0] == 0x08 && resp[1] == 0x72 && resp[5] == 0x07)
            {
                int pct = resp[7];
                if (pct > 100) continue;
                return new BatteryReading
                {
                    Key = spec.Key,
                    DisplayName = spec.DisplayName,
                    Percent = pct,
                    Source = Name,
                    UpdatedAt = DateTimeOffset.Now,
                };
            }
        }
        return null;
    }
}
