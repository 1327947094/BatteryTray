namespace BatteryTray.Core;

/// <summary>
/// 低电量提醒：
/// - 默认阈值 15%（settings.LowBatteryPercent），充电中不提醒
/// - 同一设备默认 24 小时一次（settings.LowBatteryIntervalHours，0=每次）
/// - 应用启动后每个设备的首个新鲜成功读数：符合条件直接提醒（不受“一天一次”限制）；
///   首检全失败时不消费豁免
/// - 只对新鲜读数提醒：缓存回退/推送旧值不提醒，避免拿旧电量误报
/// 提醒时间持久化在 settings.json，跨重启仍然生效。
/// </summary>
public static class LowBatteryMonitor
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> StartupSeen = new();

    /// <summary>需要弹 toast 时触发（在刷新线程；订阅方自行切 UI 线程）。</summary>
    public static event Action<BatteryReading, int>? Alert;

    public static void Check(IReadOnlyList<BatteryReading> readings)
    {
        var pending = new List<(BatteryReading Reading, int Threshold)>();
        try
        {
            SettingsStore.Update(s =>
            {
                var now = DateTimeOffset.Now;
                // 新鲜度阈值：刷新间隔的 2 倍 + 60s，下限 180s。
                // 正常协议读数 UpdatedAt≈now、键盘推送 ≤45s，都在阈值内；
                // 缓存回退（Source 带“（缓存）”）与推送旧值会被排除。
                int intervalSec = Math.Clamp(s.IntervalSeconds, 30, 1800);
                double freshSeconds = Math.Max(180, intervalSec * 2 + 60);

                bool IsFresh(BatteryReading r)
                {
                    if (!r.Success || r.UpdatedAt == null) return false;
                    if (r.Source.EndsWith("（缓存）", StringComparison.Ordinal)) return false;
                    double age = (now - r.UpdatedAt.Value).TotalSeconds;
                    return age <= freshSeconds && age >= -300; // 容忍 5 分钟时钟偏差
                }

                bool dirty = false;
                foreach (var r in readings)
                {
                    if (!IsFresh(r) || r.Percent is null) continue;

                    bool bypass;
                    lock (Gate) bypass = StartupSeen.Add(r.Key); // 首个新鲜成功读数才消费豁免

                    if (r.Percent.Value >= s.LowBatteryPercent) continue;
                    if (r.Charge is ChargeState.Charging or ChargeState.FastCharging) continue; // 正在充电不打扰

                    s.LowBatteryLastAlert.TryGetValue(r.Key, out var last);
                    bool due = bypass
                               || s.LowBatteryIntervalHours <= 0
                               || last == default
                               || last > now // 未来时间（时钟回拨/手改）：按已到期处理
                               || (now - last).TotalHours >= s.LowBatteryIntervalHours;
                    if (!due) continue;

                    s.LowBatteryLastAlert[r.Key] = now;
                    dirty = true;
                    pending.Add((r, s.LowBatteryPercent));
                }
                // 先落盘再逐个通知：订阅方异常/崩溃不丢“已提醒”记录，也互不影响
                return dirty;
            });
        }
        catch (Exception ex)
        {
            // 提醒失败不影响电量刷新（记日志）
            Native.ConsoleHelper.WriteLine($"[低电量检查异常] {ex.Message}");
            return;
        }

        var handlers = Alert?.GetInvocationList();
        if (handlers == null) return;
        foreach (var (reading, threshold) in pending)
        {
            foreach (var handler in handlers)
            {
                try { ((Action<BatteryReading, int>)handler)(reading, threshold); }
                catch (Exception ex)
                {
                    Native.ConsoleHelper.WriteLine($"[低电量订阅方异常] {ex.Message}");
                }
            }
        }
    }
}
