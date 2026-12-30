using BatteryTray.Native;

namespace BatteryTray.Core;

/// <summary>
/// 键盘电量推送监听：A98 dongle（260D:0037）在 FF00/0001 vendor 输入通道周期推送状态帧，
/// 电池帧形如 `04 07 01 01 00 &lt;Level&gt; …`（电量=字节[5]，实测 0x51=81% 与 Tg feature 查询一致），
/// 约每 12 秒一帧，**键盘无线休眠时依然推送**（dongle 侧缓存）——比 feature 轮询可靠。
/// 常驻一个后台线程：overlapped 长超时读各 FF00 集合（单通道 6s），空闲近零 CPU；
/// 通道集合未变化时复用现有句柄，不周期性销毁重建。
/// </summary>
public static class KeyboardPushMonitor
{
    private static int _started;
    private static IReadOnlyList<HidInterfaceInfo>? _pendingInterfaces;
    private static bool _disconnected;
    private static readonly AutoResetEvent Rescan = new(false);
    private static int _generation;
    private static int _percent = -1;
    private static DateTimeOffset _at;
    private static int _charge = (int)ChargeState.Unknown;
    private static readonly object Gate = new();

    /// <summary>复用刷新线程已枚举的接口，唤醒正在退避的监听线程。</summary>
    public static void EnsureStarted(IReadOnlyList<HidInterfaceInfo> interfaces)
    {
        Interlocked.Exchange(ref _pendingInterfaces, interfaces);
        Rescan.Set();
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        new Thread(Loop) { IsBackground = true, Name = "BatteryTray.Keyboard" }.Start();
    }

    /// <summary>“重新读取设备”：清缓存 + 强制下一轮重建通道。</summary>
    public static void ResetChannels()
    {
        lock (Gate)
        {
            _generation++;
            Interlocked.Exchange(ref _pendingInterfaces, null);
            Monitor.PulseAll(Gate);
            _percent = -1;
            _at = default;
            _charge = (int)ChargeState.Unknown;
        }
        Rescan.Set();
    }

    /// <summary>取缓存电量；maxAge 秒内算新鲜。无数据返回 null。</summary>
    public static BatteryReading? TryGet(DeviceSpec spec, int maxAgeSeconds, bool cached = false)
    {
        lock (Gate)
        {
            if (_percent < 0 || (_disconnected && !cached)) return null;
            if ((DateTimeOffset.Now - _at).TotalSeconds > maxAgeSeconds) return null;
            return new BatteryReading
            {
                Key = spec.Key,
                DisplayName = spec.DisplayName,
                Percent = _percent,
                Source = cached ? "无线推送监听（FF00）（缓存）" : "无线推送监听（FF00）",
                Charge = (ChargeState)_charge,
                UpdatedAt = _at,
            };
        }
    }

    public static BatteryReading? WaitForFresh(DeviceSpec spec, int timeoutMs)
    {
        lock (Gate)
        {
            var current = TryGet(spec, 45);
            if (current != null) return current;
            // 检查缓存与进入等待共用同一把锁，避免错过首帧。重扫也会唤醒等待者。
            Monitor.Wait(Gate, timeoutMs);
            return TryGet(spec, 45);
        }
    }

    private static void MarkDisconnected()
    {
        lock (Gate)
        {
            _disconnected = true;
            Monitor.PulseAll(Gate);
        }
    }

    private static void Loop()
    {
        var channels = new List<(HidInterfaceInfo info, HidChannel ch)>();
        DateTime reenumAt = DateTime.MinValue;
        int backoffSeconds = 30;          // 无通道时重枚举间隔：30s 起退避，上限 120s
        int lastChannelCount = -1;        // 日志只在状态变化时写
        int lastIfaceCount = -1;

        int generation = -1;
        while (true)
        {
            try
            {
                int requested = Volatile.Read(ref _generation);
                bool forced = generation != requested;
                generation = requested;
                if (forced) backoffSeconds = 30;
                // 无通道时也遵守重枚举间隔（退避），不再每 2s 全量枚举
                var snapshot = Interlocked.Exchange(ref _pendingInterfaces, null);
                if (snapshot != null || forced || DateTime.UtcNow >= reenumAt)
                {
                    var keyboard = DeviceSpec.Keyboard;
                    var interfaces = snapshot ?? HidEnumerator.EnumerateForDevice(keyboard.VendorId, keyboard.ProductId);
                    var ifaces = interfaces.Where(i =>
                        keyboard.Matches(i.VendorId, i.ProductId) &&
                        i.UsagePage == 0xFF00 && i.InputReportByteLength >= 6 &&
                        !i.IsSystemExclusiveTopLevel).ToList();

                    // 接口路径集合未变化且非强制重扫：复用现有通道，不销毁重开句柄
                    bool samePaths = !forced
                        && channels.Count == ifaces.Count
                        && channels.All(c => ifaces.Any(i =>
                            string.Equals(i.DevicePath, c.info.DevicePath, StringComparison.OrdinalIgnoreCase)));
                    if (!samePaths)
                    {
                        if (channels.Count > 0) MarkDisconnected();
                        foreach (var (_, old) in channels) old.Dispose();
                        channels.Clear();
                        foreach (var i in ifaces)
                        {
                            var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength,
                                needRead: true, needWrite: false);
                            if (ch.CanRead) channels.Add((i, ch));
                            else ch.Dispose();
                        }
                    }
                    if (channels.Count != lastChannelCount || ifaces.Count != lastIfaceCount)
                    {
                        Native.ConsoleHelper.WriteLine($"[kbd-push] 监听启动 通道={channels.Count}（FF00 接口 {ifaces.Count}）");
                        lastChannelCount = channels.Count;
                        lastIfaceCount = ifaces.Count;
                    }
                    if (channels.Count > 0)
                    {
                        backoffSeconds = 30;
                        reenumAt = DateTime.UtcNow.AddSeconds(60); // 每60s兜底核对接口集合（拔插容错）
                    }
                    else
                    {
                        reenumAt = DateTime.UtcNow.AddSeconds(backoffSeconds);
                        backoffSeconds = Math.Min(120, backoffSeconds * 2);
                    }
                }

                if (channels.Count == 0)
                {
                    Rescan.WaitOne((int)Math.Clamp((reenumAt - DateTime.UtcNow).TotalMilliseconds, 1, 120000));
                    continue;
                }

                // 长读超时：推送约 12s 一帧，单通道挂 6s 等待（唤醒从约 1Hz 降到约 0.17Hz）；
                // 多通道时串行轮询仍用 800ms，避免后面的通道被饿死。
                int readTimeoutMs = channels.Count == 1 ? 6000 : 800;
                bool disconnected = false;
                bool gotAny = false;
                bool gotBattery = false;
                foreach (var (_, ch) in channels)
                {
                    var resp = ch.ReadTimeout(readTimeoutMs);
                    if (generation != Volatile.Read(ref _generation)) break;
                    if (resp == null)
                    {
                        if (ch.LastReadNullKind == 1) continue; // 正常静默
                        disconnected = true;
                        break;
                    }
                    gotAny = true;
                    if (Native.ConsoleHelper.DebugEnabled)
                        Native.ConsoleHelper.WriteDebug($"[kbd-push] 帧 {Convert.ToHexString(resp.AsSpan(0, Math.Min(12, resp.Length)))}");
                    if (resp.Length >= 6 && resp[0] == 0x04 && resp[1] == 0x07 && resp[5] <= 100)
                    {
                        gotBattery = true;
                        lock (Gate)
                        {
                            if (generation != _generation) break;
                            bool changed = _percent != resp[5];
                            _disconnected = false;
                            _percent = resp[5];
                            _at = DateTimeOffset.Now;
                            // 推送帧 [4] 作为充电标志（0=未充/1=充电中，待插电实测确认；[3] 恒01视为已连接）
                            _charge = resp.Length >= 5
                                ? (int)(resp[4] == 1 ? ChargeState.Charging : resp[4] == 0 ? ChargeState.Normal : ChargeState.Unknown)
                                : (int)ChargeState.Unknown;
                            Monitor.PulseAll(Gate);
                            if (changed)
                                Native.ConsoleHelper.WriteLine($"[kbd-push] 捕获电量帧 level={resp[5]} chargeByte={resp[4]}");
                        }
                    }
                }
                if (disconnected)
                {
                    MarkDisconnected();
                    foreach (var (_, old) in channels) old.Dispose();
                    channels.Clear();
                    reenumAt = DateTime.UtcNow.AddSeconds(2);
                    continue;
                }
                // 读本身已长阻塞；只有非电量帧连发时小歇，防忙循环刷帧
                if (gotAny && !gotBattery) Thread.Sleep(50);
            }
            catch
            {
                MarkDisconnected();
                // 句柄失效等：清空后按退避间隔重枚举（避免异常时高频枚举）
                foreach (var (_, old) in channels) { try { old.Dispose(); } catch { } }
                channels.Clear();
                lastChannelCount = -1;
                lastIfaceCount = -1;
                reenumAt = DateTime.UtcNow.AddSeconds(backoffSeconds);
                backoffSeconds = Math.Min(120, backoffSeconds * 2);
                Rescan.WaitOne((int)Math.Clamp((reenumAt - DateTime.UtcNow).TotalMilliseconds, 1, 120000));
            }
        }
    }
}
