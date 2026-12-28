namespace BatteryTray.Core;

/// <summary>一个 HID 设备接口（顶层集合）的静态信息。</summary>
public sealed class HidInterfaceInfo
{
    public required string DevicePath { get; init; }
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort Version { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public ushort InputReportByteLength { get; init; }
    public ushort OutputReportByteLength { get; init; }
    public ushort FeatureReportByteLength { get; init; }
    public string? Manufacturer { get; init; }
    public string? Product { get; init; }
    public string? Serial { get; init; }

    /// <summary>系统独占的顶层集合（鼠标/键盘/笔/触摸）：只能 access=0 打开。</summary>
    public bool IsSystemExclusiveTopLevel =>
        UsagePage == 0x01 && Usage is 0x01 or 0x02 or 0x04 or 0x05 or 0x06 or 0x07 or 0x08;

    public string VidPid => $"{VendorId:X4}:{ProductId:X4}";

    public override string ToString() =>
        $"{VidPid}  usage {UsagePage:X4}/{Usage:X4}  in{InputReportByteLength}/out{OutputReportByteLength}/feat{FeatureReportByteLength}  {Product ?? "?"}";
}
