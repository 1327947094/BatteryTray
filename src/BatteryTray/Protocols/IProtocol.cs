namespace BatteryTray.Protocols;

public interface IProtocol
{
    string Name { get; }
    bool Applies(Core.DeviceSpec spec, Core.HidInterfaceInfo iface);
    /// <summary>返回 null 表示失败（继续链上的下一个协议）。</summary>
    Core.BatteryReading? TryRead(Core.DeviceSpec spec, Core.HidInterfaceInfo iface);
}
