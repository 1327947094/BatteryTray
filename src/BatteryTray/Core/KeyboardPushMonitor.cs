using BatteryTray.Native;

namespace BatteryTray.Core;

/// <summary>
/// 键盘电量推送监听：A98 dongle（260D:0037）在 FF00/0001 vendor 输入通道周期推送状态帧，
/// 电池帧形如 `04 07 01 01 00 &lt;Level&gt; …`（电量=字节[5]，实测 0x51=81% 与 Tg feature 查询一致），
/// 约每 12 秒一帧，**键盘无线休眠时依然推送**（dongle 侧缓存）——比 feature 轮询可靠。
/// 常驻一个线程池循环：overlapped 读 1s 超时轮询各 FF00 集合，空闲近零 CPU。
/// </summary>
public static class KeyboardPushMonitor
{
    private static int _started;
    private static int _forceReenum;
    private static int _percent = -1;
    private static DateTimeOffset _at;
    private static int _charge = (int)ChargeState.Unknown;
    private static readonly object Gate = new();

    /// <summary>幂等启动后台监听。</summary>
    public static void EnsureStarted()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        Task.Run(Loop);
    }

    /// <summary>“重新读取设备”：清缓存 + 强制下一轮重建通道。</summary>
    public static void ResetChannels()
    {
        lock (Gate)
        {
            _percent = -1;
            _at = default;
            _charge = (int)ChargeState.Unknown;
        }
        Interlocked.Exchange(ref _forceReenum, 1);
    }

    /// <summary>取缓存电量；maxAge 秒内算新鲜。无数据返回 null。</summary>
    public static BatteryReading? TryGet(DeviceSpec spec, int maxAgeSeconds)
    {
        lock (Gate)
        {
            if (_percent < 0) return null;
            if ((DateTimeOffset.Now - _at).TotalSeconds > maxAgeSeconds) return null;
            return new BatteryReading
            {
                Key = spec.Key,
                DisplayName = spec.DisplayName,
                Percent = _percent,
                Source = "无线推送监听（FF00）",
                Charge = (ChargeState)_charge,
                UpdatedAt = _at,
            };
        }
    }

    private static void Loop()
    {
        var channels = new List<(HidInterfaceInfo info, HidChannel ch)>();
        DateTime reenumAt = DateTime.MinValue;

        while (true)
        {
            try
            {
                if (channels.Count == 0 || DateTime.UtcNow >= reenumAt
                    || Interlocked.Exchange(ref _forceReenum, 0) == 1)
                {
                    foreach (var (_, old) in channels) old.Dispose();
                    channels.Clear();
                    var ifaces = HidEnumerator.EnumerateAll().Where(i =>
                        i.VendorId == 0x260D && i.ProductId == 0x0037 &&
                        i.UsagePage == 0xFF00 && i.InputReportByteLength >= 6 &&
                        !i.IsSystemExclusiveTopLevel).ToList();
                    foreach (var i in ifaces)
                    {
                        var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength,
                            needRead: true, needWrite: false);
                        if (ch.CanRead) channels.Add((i, ch));
                    }
                    Native.ConsoleHelper.WriteLine($"[kbd-push] 监听启动 通道={channels.Count}（FF00 接口 {ifaces.Count}）");
                    reenumAt = DateTime.UtcNow.AddSeconds(30); // 每30s兜底重枚举（拔插容错）
                }

                if (channels.Count == 0)
                {
                    Thread.Sleep(2000);
                    continue;
                }

                bool gotAny = false;
                foreach (var (_, ch) in channels)
                {
                    var resp = ch.ReadTimeout(800);
                    if (resp == null) continue;
                    gotAny = true;
                    Native.ConsoleHelper.WriteLine($"[kbd-push] 帧 {Convert.ToHexString(resp.AsSpan(0, Math.Min(12, resp.Length)))}");
                    if (resp.Length >= 6 && resp[1] == 0x07 && resp[5] <= 100)
                    {
                        lock (Gate)
                        {
                            bool changed = _percent != resp[5];
                            _percent = resp[5];
                            _at = DateTimeOffset.Now;
                            // 推送帧 [4] 作为充电标志（0=未充/1=充电中，待插电实测确认；[3] 恒01视为已连接）
                            _charge = resp.Length >= 5
                                ? (int)(resp[4] == 1 ? ChargeState.Charging : resp[4] == 0 ? ChargeState.Normal : ChargeState.Unknown)
                                : (int)ChargeState.Unknown;
                            if (changed)
                                Native.ConsoleHelper.WriteLine($"[kbd-push] 捕获电量帧 level={resp[5]} chargeByte={resp[4]}");
                        }
                    }
                }
                if (!gotAny) Thread.Sleep(200); // 全部超时后小歇，保持空闲低占用
            }
            catch
            {
                // 句柄失效等：清空重枚举
                foreach (var (_, old) in channels) { try { old.Dispose(); } catch { } }
                channels.Clear();
                Thread.Sleep(2000);
            }
        }
    }
}
