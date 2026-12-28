namespace BatteryTray.Core;

/// <summary>
/// 低电量提醒：
/// - 默认阈值 15%（settings.LowBatteryPercent），充电中不提醒
/// - 同一设备默认 24 小时一次（settings.LowBatteryIntervalHours，0=每次）
/// - 应用启动后的第一次刷新：符合条件直接提醒（不受“一天一次”限制）
/// 提醒时间持久化在 settings.json，跨重启仍然生效。
/// </summary>
public static class LowBatteryMonitor
{
    private static int _startupChecked;

    /// <summary>需要弹 toast 时触发（在刷新线程；订阅方自行切 UI 线程）。</summary>
    public static event Action<BatteryReading, int>? Alert;

    public static void Check(IReadOnlyList<BatteryReading> readings)
    {
        try
        {
            var s = SettingsStore.Load();
            // 第一次检查 = 启动首检：直接放行
            bool bypass = Interlocked.Exchange(ref _startupChecked, 1) == 0;

            bool dirty = false;
            var now = DateTimeOffset.Now;
            foreach (var r in readings)
            {
                if (!r.Success || r.Percent is null) continue;
                if (r.Percent.Value >= s.LowBatteryPercent) continue;
                if (r.Charge is ChargeState.Charging or ChargeState.FastCharging) continue; // 正在充电不打扰

                s.LowBatteryLastAlert.TryGetValue(r.Key, out var last);
                bool due = bypass
                           || s.LowBatteryIntervalHours <= 0
                           || last == default
                           || (now - last).TotalHours >= s.LowBatteryIntervalHours;
                if (!due) continue;

                s.LowBatteryLastAlert[r.Key] = now;
                dirty = true;
                Alert?.Invoke(r, s.LowBatteryPercent);
            }
            if (dirty) SettingsStore.Save(s);
        }
        catch (Exception ex)
        {
            // 提醒失败不影响电量刷新（记日志）
            Native.ConsoleHelper.WriteLine($"[低电量检查异常] {ex.Message}");
        }
    }
}
