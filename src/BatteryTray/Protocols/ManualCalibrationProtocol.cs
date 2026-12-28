using System.Globalization;
using BatteryTray.Core;

namespace BatteryTray.Protocols;

/// <summary>
/// 手动标定：按 settings.json 里的标定条目（Report ID / 电量字节下标 / 倍率 / 可选请求帧）读数。
/// </summary>
public sealed class ManualCalibrationProtocol : IProtocol
{
    public string Name => "手动标定";

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => SettingsStore.FindCalibration(iface.VendorId, iface.ProductId) != null;

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        var cal = SettingsStore.FindCalibration(iface.VendorId, iface.ProductId);
        if (cal == null) return null;
        if (cal.ByteIndex < 0) return null;

        using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
        if (!ch.CanRead) return null;

        byte[]? frame = cal.RequestFrame;
        if (frame != null && ch.CanWrite)
            ch.WriteTimeout(frame, 300);

        int timeout = cal.TimeoutMs > 0 ? cal.TimeoutMs : Math.Max(spec.RequestTimeoutMs, 600);
        // 循环读到 ReportId 匹配的帧或超时，避免拿无关输入报告的字节当电量
        byte[]? report = null;
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        while (DateTime.UtcNow < deadline)
        {
            int remain = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
            var frame = ch.ReadTimeout(remain);
            if (frame == null) break;
            if (frame.Length > cal.ByteIndex && frame[0] == (byte)cal.ReportId)
            {
                report = frame;
                break;
            }
        }
        if (report == null) return null;

        double raw = report[cal.ByteIndex];
        double scaled = raw * cal.Multiplier + cal.Offset;
        int pct = (int)Math.Round(scaled);
        if (pct is < 0 or > 100) return null;

        return new BatteryReading
        {
            Key = spec.Key,
            DisplayName = spec.DisplayName,
            Percent = pct,
            Source = $"{Name}（字节[{cal.ByteIndex}]×{cal.Multiplier.ToString(CultureInfo.InvariantCulture)}）",
            UpdatedAt = DateTimeOffset.Now,
        };
    }
}
