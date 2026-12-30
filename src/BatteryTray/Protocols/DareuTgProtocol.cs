using System.Runtime.InteropServices;
using BatteryTray.Core;
using BatteryTray.Native;

namespace BatteryTray.Protocols;

/// <summary>
/// 达尔优自研（Tg）固件电量查询 —— A98 键盘 dongle（260D:0037，FwType=0）：
/// ReportId=0x00（2.4G/有线；仅蓝牙 0x07），Feature 65 字节（id+64 payload）。
/// 帧（含 id）：[0]=00 [1]=TargetId [2]=HDR_SIZE [3]=0x07 CLASS_POWER [4]=0x80 GET [5]=profile [6+]=payload。
/// 无线键盘 TargetId=(连接槽位)&lt;&lt;4（0x10/0x20/0x30，见 GetWirelessConnectState 的计算），有线=0。
/// SetFeature → 轮询 GetFeature（dongle 先等 50ms），(status&0x0F)==0x02 且 class/cmd 回显才认。
/// 回复 payload：[0]=Status 0正常/1普通充/2快充 [1]=Level [2]=MaxLevel [3]=Critical；
/// 对应 Windows：Level = resp[8]（resp[0]=id, status=resp[1], PAYLOAD_BASE=6）。
/// 来源：dr.dareu.com/js/device.js + tgdevice.js（GetBatteryStatus/CommandProcess/GetWirelessConnectState）。
/// </summary>
public sealed class DareuTgProtocol : IProtocol
{
    public string Name => "达尔优 Tg Feature";

    private const byte ClassPower = 0x07;
    private const byte GetCmd = 0x80;

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => spec.Key == "keyboard"
           && iface.VendorId == 0x260D
           && iface.FeatureReportByteLength == 65;

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
        => TryReadCore(spec, iface, quickProbe: false);

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface,
        IReadOnlyList<HidInterfaceInfo> allInterfaces, bool quickProbe)
        => TryReadCore(spec, iface, quickProbe);

    private BatteryReading? TryReadCore(DeviceSpec spec, HidInterfaceInfo iface, bool quickProbe)
    {
        using var h = Open(iface, write: true) ?? Open(iface, write: false);
        if (h == null)
        {
            Native.ConsoleHelper.WriteLine("[tg-kbd] 打开句柄失败");
            return null;
        }

        if (!quickProbe)
        {
            // 通道预检：dongle 连接状态（CLASS_DEVICE + 0xA0）——只用于日志，验证 feature 通道活性
            var st = Send(h, 0x00, 0x07, 0x00, 0xA0) ? PollOnce(h, 0x00, 0x00, 0xA0, 300) : null;
            if (st != null)
            {
                if (Native.ConsoleHelper.DebugEnabled)
                    Native.ConsoleHelper.WriteDebug($"[tg-kbd] dongle状态 {Convert.ToHexString(st.AsSpan(0, 16))} connectCount={st[7]}");
            }
            else
                Native.ConsoleHelper.WriteLine("[tg-kbd] dongle状态查询无回（feature 通道疑不响应）");
        }

        return QueryBattery(spec, quickProbe, targetId =>
            Send(h, targetId, 0x03, ClassPower, GetCmd)
                ? PollOnce(h, targetId, ClassPower, GetCmd, 350)
                : null);
    }

    internal BatteryReading? QueryBattery(DeviceSpec spec, bool quickProbe, Func<byte, byte[]?> query)
    {
        // 电池查询：无线槽位 TargetId=(i+1)<<4，另兜底有线 0。
        // 轮转扫描（每轮每槽各试一次），避免在错槽位连续耗两轮超时。
        ReadOnlySpan<byte> targetIds = [0x10, 0x20, 0x30, 0x00];
        for (int attempt = 0; attempt < (quickProbe ? 1 : 2); attempt++)
        {
            foreach (byte targetId in targetIds)
            {
                if (KeyboardPushMonitor.TryGet(spec, 45) is { } push) return push;
                var resp = query(targetId);
                if (resp is not { Length: >= 10 }) continue;

                int status = resp[1 + 6 + 0];
                int level = resp[1 + 6 + 1];
                int maxLevel = resp[1 + 6 + 2];
                if (Native.ConsoleHelper.DebugEnabled)
                    Native.ConsoleHelper.WriteDebug($"[tg-kbd] ready tid={targetId:X2} status={status} level={level} max={maxLevel}");
                // MaxLevel 异常（0 或 level 超过 max）拒绝该帧；否则按 MaxLevel 缩放到百分比
                if (maxLevel > 0 && level <= maxLevel)
                {
                    int percent = (int)Math.Round(level * 100.0 / maxLevel);
                    return new BatteryReading
                    {
                        Key = spec.Key,
                        DisplayName = spec.DisplayName,
                        Percent = percent,
                        Source = Name,
                        Charge = JmBatteryProtocol.MapStatus(status),
                        UpdatedAt = DateTimeOffset.Now,
                    };
                }
            }
        }
        Native.ConsoleHelper.WriteLine("[tg-kbd] 所有 TargetId 均无有效电量回复");
        return null;
    }

    private static bool Send(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte targetId, byte size, byte cls, byte cmd)
    {
        var req = new byte[65];
        req[0] = 0x00;     // ReportId（2.4G/有线 = 0x00）
        req[1] = targetId; // HDR_STATUS = TargetId
        req[2] = size;     // HDR_SIZE
        req[3] = cls;      // HDR_CLASS
        req[4] = cmd;      // HDR_COMMAND
        req[5] = 0x00;     // HDR_PROFILE
        bool ok = HidNative.HidD_SetFeature(h, req, 65);
        if (!ok)
            Native.ConsoleHelper.WriteLine($"[tg-kbd] SetFeature失败 tid={targetId:X2} err={Marshal.GetLastWin32Error()}");
        Thread.Sleep(50); // js：dongle 场景先等 50ms
        return ok;
    }

    /// <summary>轮询 GetFeature：(status&0xF)==0x02、class/cmd 回显匹配、
    /// 且 HDR_STATUS 高半字节回显 TargetId（低半字节为状态）才算就绪。</summary>
    private static byte[]? PollOnce(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte wantTargetId, byte wantClass, byte wantCmd, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        do
        {
            var resp = new byte[65];
            resp[0] = 0x00;
            if (HidNative.HidD_GetFeature(h, resp, 65))
            {
                int status = resp[1];
                if ((status & 0x0F) == 0x02 && (status & 0xF0) == (wantTargetId & 0xF0)
                    && resp[3] == wantClass && resp[4] == wantCmd)
                    return resp;
            }
            Thread.Sleep(10);
        } while (Environment.TickCount64 < deadline);
        return null;
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle? Open(HidInterfaceInfo iface, bool write)
    {
        uint access = write ? KernelNative.GENERIC_READ | KernelNative.GENERIC_WRITE : 0;
        var h = KernelNative.CreateFileW(iface.DevicePath, access,
            KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); return null; }
        return h;
    }
}
