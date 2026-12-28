namespace BatteryTray.Core;

/// <summary>要读的设备定义 + 协议链。</summary>
public sealed class DeviceSpec
{
    public required string Key { get; init; }           // "mouse" / "headset" / "keyboard"
    public required string DisplayName { get; init; }
    public required ushort VendorId { get; init; }
    public required ushort ProductId { get; init; }
    /// <summary>备选 VID/PID（耳机电量 dongle 另一个 VID：0x3654）。</summary>
    public (ushort Vid, ushort Pid)[] ExtraIds { get; init; } = Array.Empty<(ushort, ushort)>();
    /// <summary>按顺序尝试的协议名。</summary>
    public required string[] ProtocolChain { get; init; }
    public bool MonitorByDefault { get; init; }
    /// <summary>请求超时（毫秒）。</summary>
    public int RequestTimeoutMs { get; init; } = 1000;
    /// <summary>读不到回复时的用户提示。</summary>
    public string? OfflineHint { get; init; }

    public bool Matches(ushort vid, ushort pid)
    {
        if (vid == VendorId && pid == ProductId) return true;
        foreach (var (v, p) in ExtraIds)
            if (vid == v && (p == 0 || pid == p)) return true;
        return false;
    }

    public static readonly DeviceSpec Mouse = new()
    {
        Key = "mouse",
        DisplayName = "达尔优 EM901 鼠标",
        VendorId = 0x260D,
        ProductId = 0x1074,
        ProtocolChain = new[] { "jm-battery", "nordic-atk", "standard-hid", "vendor-table", "hidpp", "manual" },
        MonitorByDefault = true,
        RequestTimeoutMs = 900,
        OfflineHint = "没收到回复，试着动一下鼠标",
    };

    public static readonly DeviceSpec Headset = new()
    {
        Key = "headset",
        DisplayName = "Hecate G5 Max 耳机",
        VendorId = 0x35BB,
        ProductId = 0xA00B,
        ExtraIds = new[] { ((ushort)0x3654, (ushort)0) }, // JL_RCSP dongle 的 HID VID
        ProtocolChain = new[] { "hc-battery", "jl-rcsp", "standard-hid", "manual" },
        MonitorByDefault = true,
        RequestTimeoutMs = 1500,
        OfflineHint = "耳机没开机或没连上（dongle 不回复）",
    };

    public static readonly DeviceSpec Keyboard = new()
    {
        Key = "keyboard",
        DisplayName = "达尔优 A98 键盘",
        VendorId = 0x260D,
        ProductId = 0x0037,
        ProtocolChain = new[] { "dareu-tg", "standard-hid", "manual" },
        MonitorByDefault = false,
        RequestTimeoutMs = 1500,
        OfflineHint = "键盘没回复（无线休眠中？敲一下键盘再刷新）",
    };

    public static readonly DeviceSpec[] All = { Mouse, Headset, Keyboard };
}
