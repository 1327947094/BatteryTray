using BatteryTray.Core;
using BatteryTray.Native;

namespace BatteryTray.Protocols;

/// <summary>
/// HECATE G5 Max（35BB:A00B）HC 协议（JMSDK 系）：
/// 集合：FF02/64 字节，可写 Report ID = 0xD0（col03，输入同 ID）。
/// 查询：[D0][35][BB][03][01][00…]；回复：[id][35][BB][len][payload…]；电量 = resp[5]。
/// 关键实现（实证可靠路径）：**每一轮都用全新 HidChannel 单写单读**（与 --probe 一致），
/// 不复用通道连读——长时间运行的实例复用通道时曾出现持续性读超时，而全新句柄始终可靠。
/// </summary>
public sealed class HcBatteryProtocol : IProtocol
{
    public string Name => "HC 协议";

    private const byte ReportId = 0xD0;

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
        => spec.Key == "headset"
           && iface.UsagePage == 0xFF02
           && iface.OutputReportByteLength >= 64
           && iface.InputReportByteLength >= 64;

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
        => TryReadCore(spec, iface, quickProbe: false);

    /// <summary>
    /// 定时刷新短探测：只发一次查询、等一次回复（≤约 1.2s），失败直接返回 null，
    /// 不等 RF 链路、不做离线探测。耳机 dongle 与音频共用 2.4G 链路，
    /// 长重试链会挤占音频调度造成电音；长等待只留给手动刷新/启动（quickProbe=false）。
    /// </summary>
    public BatteryReading? TryRead(
        DeviceSpec spec, HidInterfaceInfo iface,
        IReadOnlyList<HidInterfaceInfo> allInterfaces, bool quickProbe)
        => TryReadCore(spec, iface, quickProbe);

    private BatteryReading? TryReadCore(DeviceSpec spec, HidInterfaceInfo iface, bool quickProbe)
    {
        byte[] QueryFrame(byte cmd, byte sub)
        {
            var q = new byte[iface.OutputReportByteLength];
            q[0] = ReportId; q[1] = 0x35; q[2] = 0xBB; q[3] = cmd; q[4] = sub;
            return q;
        }

        // 主查询（每轮全新通道，单写单读）：手动/启动 4 轮，定时短探测只 1 轮
        int maxAttempts = quickProbe ? 1 : 4;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (attempt > 0) Thread.Sleep(100);
            using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
            if (!ch.CanRead || !ch.CanWrite) return null;
            if (!ch.WriteTimeout(QueryFrame(0x03, 0x01), 300))
            {
                if (attempt == 0)
                    Native.ConsoleHelper.WriteLine($"[hc] 写失败 err={ch.LastError} usage={iface.UsagePage:X4}/{iface.Usage:X4}（非 D0 集合？）");
                return null;
            }
            var resp = ch.ReadTimeout(attempt == 0 ? 900 : 800);
            if (resp != null && Native.ConsoleHelper.DebugEnabled)
                Native.ConsoleHelper.WriteDebug($"[hc] 原始帧 {Convert.ToHexString(resp.AsSpan(0, Math.Min(12, resp.Length)))}");
            if (TryParseBattery(spec, resp)) return BatteryOf(spec, resp!, fromLinkWait: false);
        }

        // 定时短探测到此为止：不等链路、不离线探测，失败交给上层退避
        if (quickProbe) return null;

        // 耳机刚开机：等 RF 链路建立（每轮仍全新通道）
        for (int w = 0; w < 4; w++)
        {
            Thread.Sleep(1200);
            using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
            if (!ch.CanRead || !ch.CanWrite) return null;
            if (!ch.WriteTimeout(QueryFrame(0x03, 0x01), 300)) return null;
            var resp = ch.ReadTimeout(800);
            if (resp != null && TryParseBattery(spec, resp))
            {
                if (Native.ConsoleHelper.DebugEnabled)
                    Native.ConsoleHelper.WriteDebug($"[hc] 链路就绪后读到 level={resp[5]}（等链第{w + 1}轮）");
                return BatteryOf(spec, resp, fromLinkWait: true);
            }
        }
        Native.ConsoleHelper.WriteLine("[hc] 等链路补询结束仍未应答");

        // 离线探测：(03,00) 状态查询（连接标志 = resp[5]：1=已连 0=未连）
        string hint = OfflineHint(iface);
        Native.ConsoleHelper.WriteLine($"[hc] 结论: {hint}");
        return new BatteryReading
        {
            Key = spec.Key,
            DisplayName = spec.DisplayName,
            Percent = null,
            Source = Name,
            Hint = hint,
        };
    }

    private static bool TryParseBattery(DeviceSpec spec, byte[]? resp)
        => resp is { Length: >= 7 }
           && resp[0] == ReportId && resp[1] == 0x35 && resp[2] == 0xBB
           && resp[3] >= 3 && resp[5] <= 100;

    private BatteryReading BatteryOf(DeviceSpec spec, byte[] resp, bool fromLinkWait)
        => new()
        {
            Key = spec.Key,
            DisplayName = spec.DisplayName,
            Percent = resp[5],
            Source = Name,
            Charge = JmBatteryProtocol.MapStatus(resp[6]),
            UpdatedAt = DateTimeOffset.Now,
        };

    private static string OfflineHint(HidInterfaceInfo iface)
    {
        try
        {
            using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
            if (!ch.CanRead || !ch.CanWrite) return "dongle 无应答（检查接收器）";
            var q = new byte[iface.OutputReportByteLength];
            q[0] = ReportId; q[1] = 0x35; q[2] = 0xBB; q[3] = 0x03; q[4] = 0x00;
            if (!ch.WriteTimeout(q, 300)) return "dongle 无应答（检查接收器）";

            var deadline = DateTime.UtcNow.AddMilliseconds(700);
            while (DateTime.UtcNow < deadline)
            {
                var resp = ch.ReadTimeout(250);
                if (resp == null) continue;
                if (resp.Length >= 8 && resp[0] == ReportId && resp[1] == 0x35 && resp[2] == 0xBB)
                {
                    // (03,00) 回复：resp[5] = 连接状态（1=耳机已连接，0=未连接/盒中）
                    if (resp[5] == 0x00)
                        return "耳机未连接（可能在充电盒中休眠），取出或开盖后自动恢复";
                    return "dongle 有应答但电量查询无回复，稍后重试";
                }
            }
            return "dongle 状态查询无应答（检查接收器）";
        }
        catch
        {
            return "dongle 无应答（检查接收器）";
        }
    }
}
