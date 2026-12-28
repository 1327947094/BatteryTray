namespace BatteryTray.Protocols;

public interface IProtocol
{
    string Name { get; }
    bool Applies(Core.DeviceSpec spec, Core.HidInterfaceInfo iface);
    /// <summary>返回 null 表示失败（继续链上的下一个协议）；
    /// 返回 Percent=null 且带 Hint 的读数表示“有结论但没读到”，调用方应继续尝试后续协议。</summary>
    Core.BatteryReading? TryRead(Core.DeviceSpec spec, Core.HidInterfaceInfo iface);

    /// <summary>
    /// 带本轮全部接口列表的入口（需要找同设备其他集合的协议用，如 JM 的 FF01 回复通道，
    /// 避免二次全量枚举）。默认转发到单接口版本，其他协议无需改动。
    /// </summary>
    Core.BatteryReading? TryRead(
        Core.DeviceSpec spec, Core.HidInterfaceInfo iface,
        IReadOnlyList<Core.HidInterfaceInfo> allInterfaces)
        => TryRead(spec, iface);

    /// <summary>
    /// quickProbe=true 表示定时刷新的短探测预算：只做单次尝试、不等链路、
    /// 不做离线探测，避免耳机 dongle 在音频流上被重试风暴打扰（电音）。
    /// 默认忽略该标志转发到三参版本；只有重试链很长的协议（如 HC）需要重写。
    /// </summary>
    Core.BatteryReading? TryRead(
        Core.DeviceSpec spec, Core.HidInterfaceInfo iface,
        IReadOnlyList<Core.HidInterfaceInfo> allInterfaces, bool quickProbe)
        => TryRead(spec, iface, allInterfaces);
}
