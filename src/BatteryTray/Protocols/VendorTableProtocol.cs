using BatteryTray.Core;

namespace BatteryTray.Protocols;

/// <summary>
/// 兜底：厂商协议表（Endgame 0x3367、VAXEE 0x3057、Nordic 0x1915）。
/// 这几家与 ATK 同为 Nordic 系方案，按 ATK 帧格式 best-effort 尝试；
/// 无 FF05 接口或校验不过 → 交给后续链（可手动标定补帧）。
/// </summary>
public sealed class VendorTableProtocol : IProtocol
{
    public string Name => "厂商协议表";

    private static readonly ushort[] NordicFamilyVids = { 0x3367, 0x3057, 0x1915 };

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
    {
        bool knownVid = Array.IndexOf(NordicFamilyVids, iface.VendorId) >= 0;
        return knownVid && iface.UsagePage == 0xFF05
               && iface.OutputReportByteLength >= 64 && iface.InputReportByteLength >= 8;
    }

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        // 与 ATK 同族：复用其请求帧与校验（未逐家验证，失败自动落到下一环）
        var atk = new NordicAtkProtocol();
        return atk.TryRead(spec, iface);
    }
}
