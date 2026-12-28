using BatteryTray.Protocols;

namespace BatteryTray.Core;

/// <summary>
/// 电量刷新编排：枚举一次 HID → 对每个受监控设备按协议链探测。
/// 同一时刻只允许一次刷新；结果广播给 UI 与托盘。
/// </summary>
public static class BatteryService
{
    private static readonly Dictionary<string, IProtocol> Protocols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jm-battery"] = new JmBatteryProtocol(),
        ["hc-battery"] = new HcBatteryProtocol(),
        ["dareu-tg"] = new DareuTgProtocol(),
        ["dareu-feature"] = new DareuTgProtocol(),
        ["nordic-atk"] = new NordicAtkProtocol(),
        ["jl-rcsp"] = new JlRcspProtocol(),
        ["standard-hid"] = new StandardBatteryProtocol(),
        ["vendor-table"] = new VendorTableProtocol(),
        ["hidpp"] = new HidppProtocol(),
        ["manual"] = new ManualCalibrationProtocol(),
    };

    private static readonly Dictionary<string, BatteryReading> Previous = new();
    private static int _refreshing;

    private static readonly object SyncRoot = new();

    public static event Action<IReadOnlyList<BatteryReading>>? Updated;

    public static IReadOnlyList<BatteryReading> Last { get; private set; } = Array.Empty<BatteryReading>();

    private static readonly Dictionary<string, string> ShortNames = new()
    {
        ["mouse"] = "鼠标",
        ["headset"] = "耳机",
        ["keyboard"] = "键盘",
    };

    public static string ShortName(string key) =>
        ShortNames.TryGetValue(key, out var n) ? n : key;

    public static IReadOnlyList<DeviceSpec> MonitoredSpecs()
    {
        var settings = SettingsStore.Load();
        return DeviceSpec.All.Where(s => s.MonitorByDefault || (settings.MonitorKeyboard && s.Key == "keyboard")).ToList();
    }

    /// <summary>
    /// 同步刷新（线程池/命令行用）。
    /// 忙碌时的请求不再被丢弃：置“补刷”标记，当前轮结束后立刻再跑一轮
    /// （修复：启动首刷期间点刷新没反应 / 耳机刚开机时点击无效）。
    /// </summary>
    public static IReadOnlyList<BatteryReading> RefreshSync()
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _rerunRequested, 1);
            RuntimeLog.Write("刷新忙 → 已排队补刷一轮");
            return Last;
        }

        IReadOnlyList<BatteryReading> result = DoRefresh();

        // 消费排队的补刷（最多连环3次，防按键风暴）
        for (int i = 0; i < 3 && Interlocked.Exchange(ref _rerunRequested, 0) == 1; i++)
        {
            if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) break;
            result = DoRefresh();
        }
        return result;
    }

    private static int _rerunRequested;

    private static IReadOnlyList<BatteryReading> DoRefresh()
    {
        var swStart = DateTime.Now;
        try
        {
            RuntimeLog.Write("[刷新] 开始");
            var specs = MonitoredSpecs();
            List<HidInterfaceInfo> interfaces;
            try { interfaces = HidEnumerator.EnumerateAll(); }
            catch (Exception ex)
            {
                RuntimeLog.WriteException("HID枚举", ex);
                interfaces = new List<HidInterfaceInfo>();
            }

            var readings = new List<BatteryReading>(specs.Count);
            foreach (var spec in specs)
                readings.Add(ReadDevice(spec, interfaces));

            var arr = readings.ToArray();
            lock (SyncRoot)
            {
                foreach (var r in arr) Previous[r.Key] = r;
                Last = arr;
            }
            LowBatteryMonitor.Check(arr);
            Updated?.Invoke(arr);
            RuntimeLog.Write($"[刷新] 完成 用时{(DateTime.Now - swStart).TotalSeconds:0.0}s");
            return arr;
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    public static Task<IReadOnlyList<BatteryReading>> RefreshAsync() =>
        Task.Run(RefreshSync);

    /// <summary>重新读取设备：清掉内存设备缓存、强制推送监听重建通道；随后的刷新会全量重枚举 HID。</summary>
    public static void Rescan()
    {
        lock (SyncRoot) Previous.Clear();
        KeyboardPushMonitor.ResetChannels();
        RuntimeLog.Write("[重扫] 已清 Previous + 推送通道重建标记（下一轮全量重枚举）");
    }

    private static BatteryReading ReadDevice(DeviceSpec spec, List<HidInterfaceInfo> interfaces)
    {
        // 键盘：先看推送监听缓存（dongle 每~12s 推一帧，休眠也有），45s 内算新鲜
        if (spec.Key == "keyboard")
        {
            KeyboardPushMonitor.EnsureStarted();
            var fresh = KeyboardPushMonitor.TryGet(spec, 45);
            if (fresh != null) return fresh;
        }

        var candidates = interfaces.Where(i => spec.Matches(i.VendorId, i.ProductId)).ToList();

        if (candidates.Count == 0)
            return Fail(spec, "未找到设备接口", spec.OfflineHint is { } h ? $"{h}（接口不存在）" : "设备未插入/未识别");

        foreach (string key in spec.ProtocolChain)
        {
            if (!Protocols.TryGetValue(key, out var protocol)) continue;
            foreach (var iface in candidates)
            {
                BatteryReading? reading = null;
                try
                {
                    if (protocol.Applies(spec, iface))
                        reading = protocol.TryRead(spec, iface);
                }
                catch (Exception ex)
                {
                    // 协议异常视为该接口失败，继续下一候选（并记日志）
                    RuntimeLog.WriteException($"协议{key}({iface.VidPid})", ex);
                }
                if (reading != null) return reading;
            }
        }

        // 缓存回退：dongle 偶发不应答/耳机盒中断链时，
        // 8 小时内的最近成功值继续展示（保留原更新时间 → UI 显示“N 分钟前/HH:mm”），
        // 链路恢复后的下一次刷新自然被实时值替换。
        lock (SyncRoot)
        {
            if (Previous.TryGetValue(spec.Key, out var prev) && prev.Success && prev.UpdatedAt != null
                && (DateTimeOffset.Now - prev.UpdatedAt.Value).TotalHours <= 8)
            {
                return new BatteryReading
                {
                    Key = prev.Key,
                    DisplayName = prev.DisplayName,
                    Percent = prev.Percent,
                    Source = prev.Source + "（缓存）",
                    Charge = prev.Charge,
                    UpdatedAt = prev.UpdatedAt,
                    Hint = spec.OfflineHint,
                };
            }
        }

        // 键盘冷启动窗口：首帧推送要 ~12s 才到；Tg 失败后再等推送补一帧（≤8s）
        if (spec.Key == "keyboard")
        {
            for (int i = 0; i < 16; i++)
            {
                Thread.Sleep(500);
                var push = KeyboardPushMonitor.TryGet(spec, 45);
                if (push != null) return push;
            }

            // 最后兑底：监听里的任意旧值（带原更新时间）
            var stale = KeyboardPushMonitor.TryGet(spec, int.MaxValue);
            if (stale != null) return stale;
        }

        return Fail(spec, "读取失败", spec.OfflineHint);
    }

    private static BatteryReading Fail(DeviceSpec spec, string source, string? hint)
    {
        DateTimeOffset? prev = null;
        lock (SyncRoot)
        {
            if (Previous.TryGetValue(spec.Key, out var p)) prev = p.UpdatedAt;
        }
        return new BatteryReading
        {
            Key = spec.Key,
            DisplayName = spec.DisplayName,
            Percent = null,
            Source = source,
            UpdatedAt = prev,
            Hint = hint,
        };
    }

    /// <summary>--once：打印鼠标/耳机两行电量。</summary>
    public static int RunOncePrint()
    {
        var readings = RefreshSync();
        int ok = 0;
        foreach (var key in new[] { "mouse", "headset" })
        {
            var r = readings.FirstOrDefault(x => x.Key == key);
            string name = ShortName(key);
            if (r == null)
            {
                Native.ConsoleHelper.WriteLine($"{name}: 未监控");
                continue;
            }
            if (r.Success)
            {
                string charge = r.ChargeText.Length > 0 ? "·" + r.ChargeText : "";
                Native.ConsoleHelper.WriteLine($"{name}: {r.Percent}%{charge}（{r.Source}）");
                ok++;
            }
            else
            {
                Native.ConsoleHelper.WriteLine($"{name}: 读取失败（{r.Source}{(r.Hint != null ? "，" + r.Hint : "")}）");
            }
        }
        return ok == 2 ? 0 : 1;
    }
}
