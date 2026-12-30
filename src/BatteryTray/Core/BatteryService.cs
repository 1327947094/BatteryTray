using BatteryTray.Protocols;

namespace BatteryTray.Core;

/// <summary>刷新来源：决定耳机探测预算。定时=短探测+失败退避（防电音），手动/启动=长等待。</summary>
public enum RefreshReason
{
    Timed = 0,
    Manual = 1,
    Startup = 2,
}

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
    /// <summary>最近一次成功读数（失败/缓存读数不写入，避免缓存被失败冲掉、Source 后缀叠加）。</summary>
    private static readonly Dictionary<string, BatteryReading> LastSuccess = new();

    // 补刷状态机（lock 保护，修丢失唤醒）：_refreshing=有刷新在跑，_rerunRequested=跑完再补一轮
    private static readonly object RefreshGate = new();
    private static bool _refreshing;
    private static bool _rerunRequested;
    private static RefreshReason _rerunReason = RefreshReason.Timed;

    private static readonly object SyncRoot = new();
    private static int _generation;

    // 耳机防电音退避：连续探测失败后，定时刷新在 _headsetNextProbeAt 前不再打扰 dongle
    // （退避 1→2→4→5 分钟封顶）；手动刷新/启动/重扫不受退避限制，成功即清零。
    private static int _headsetFailStreak;
    private static DateTimeOffset _headsetNextProbeAt = DateTimeOffset.MinValue;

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
    public static IReadOnlyList<BatteryReading> RefreshSync(RefreshReason reason = RefreshReason.Manual)
    {
        lock (RefreshGate)
        {
            if (_refreshing)
            {
                _rerunRequested = true;
                // 补刷理由取更高优先级：手动/启动请求不能被定时刷新的短预算吞掉
                if (reason > _rerunReason) _rerunReason = reason;
                RuntimeLog.Write("刷新忙 → 已排队补刷一轮");
                return Last;
            }
            _refreshing = true;
        }

        try
        {
            IReadOnlyList<BatteryReading> result;
            int reruns = 0;
            var currentReason = reason;
            while (true)
            {
                result = DoRefresh(currentReason);
                bool again;
                lock (RefreshGate)
                {
                    // 单飞 + 最多连环补刷 3 次（防按键风暴）；检查与清标记同锁，无丢失唤醒
                    again = _rerunRequested && reruns < 3;
                    _rerunRequested = false;
                    if (again) { reruns++; currentReason = _rerunReason; }
                    else _refreshing = false;
                    _rerunReason = RefreshReason.Timed;
                }
                if (!again) return result;
            }
        }
        catch
        {
            lock (RefreshGate) { _refreshing = false; _rerunRequested = false; _rerunReason = RefreshReason.Timed; }
            throw;
        }
    }

    private static IReadOnlyList<BatteryReading> DoRefresh(RefreshReason reason)
    {
        int generation = Volatile.Read(ref _generation);
        var swStart = DateTime.Now;
        RuntimeLog.Write($"[刷新] 开始 reason={reason}");
        var specs = MonitoredSpecs();
        List<HidInterfaceInfo> interfaces;
        try { interfaces = HidEnumerator.EnumerateForDevices(specs); }
        catch (Exception ex)
        {
            RuntimeLog.WriteException("HID枚举", ex);
            interfaces = new List<HidInterfaceInfo>();
        }

        if (specs.Contains(DeviceSpec.Keyboard))
        {
            lock (SyncRoot)
            {
                if (generation != _generation) return Last;
                KeyboardPushMonitor.EnsureStarted(interfaces);
            }
        }

        // 三种设备使用互不重叠的 VID/PID。按设备并行，同一设备的协议链保持串行。
        var arr = new BatteryReading[specs.Count];
        Parallel.For(0, specs.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 },
            i => arr[i] = ReadDevice(specs[i], interfaces, reason, generation));

        lock (SyncRoot)
        {
            if (generation != _generation) return Last; // 重扫前的在途读数不得回填缓存
            foreach (var r in arr)
            {
                Previous[r.Key] = r;
                // 只有新鲜成功值进 LastSuccess：失败不销毁缓存，缓存读数不写回（防后缀叠加）
                if (r.Success && !r.Source.EndsWith("（缓存）", StringComparison.Ordinal))
                    LastSuccess[r.Key] = r;
            }
            Last = arr;
        }
        LowBatteryMonitor.Check(arr);
        Updated?.Invoke(arr);
        RuntimeLog.Write($"[刷新] 完成 用时{(DateTime.Now - swStart).TotalSeconds:0.0}s");
        return arr;
    }

    public static Task<IReadOnlyList<BatteryReading>> RefreshAsync(RefreshReason reason = RefreshReason.Manual) =>
        Task.Run(() => RefreshSync(reason));

    /// <summary>重新读取设备：清掉内存设备缓存、强制推送监听重建通道；随后的刷新会全量重枚举 HID。</summary>
    public static void Rescan()
    {
        lock (SyncRoot)
        {
            _generation++;
            Previous.Clear(); LastSuccess.Clear();
            _headsetFailStreak = 0; _headsetNextProbeAt = DateTimeOffset.MinValue;
            KeyboardPushMonitor.ResetChannels();
        }
        RuntimeLog.Write("[重扫] 已清 Previous + 推送通道重建标记（下一轮全量重枚举）");
    }

    /// <summary>
    /// 耳机防电音退避的入口：定时刷新在退避窗口内完全不探测 dongle（只回缓存/失败结论）；
    /// 实际探测失败则退避 1→2→4→5 分钟封顶，新鲜成功清零。手动/启动不被退避挡，
    /// 但失败同样计入退避，避免手动失败后定时刷新紧接着再打一轮。
    /// </summary>
    private static BatteryReading ReadDevice(DeviceSpec spec, List<HidInterfaceInfo> interfaces, RefreshReason reason, int generation)
    {
        if (spec.Key != "headset")
            return ReadDeviceCore(spec, interfaces, reason, skipProbe: false, out _);

        bool skip;
        lock (SyncRoot)
            skip = reason == RefreshReason.Timed && DateTimeOffset.Now < _headsetNextProbeAt;

        var reading = ReadDeviceCore(spec, interfaces, reason, skip, out bool probed);
        if (!probed) return reading;

        bool freshSuccess = reading.Success
            && !reading.Source.EndsWith("（缓存）", StringComparison.Ordinal);
        lock (SyncRoot)
        {
            if (generation != _generation) return reading;
            if (freshSuccess)
            {
                _headsetFailStreak = 0;
                _headsetNextProbeAt = DateTimeOffset.MinValue;
            }
            else
            {
                _headsetFailStreak++;
                int delaySec = Math.Min(60 << Math.Min(_headsetFailStreak - 1, 3), 300);
                _headsetNextProbeAt = DateTimeOffset.Now.AddSeconds(delaySec);
                RuntimeLog.Write($"[耳机] 探测失败 streak={_headsetFailStreak}，定时探测退避 {delaySec}s（手动刷新不受限）");
            }
        }
        return reading;
    }

    private static BatteryReading ReadDeviceCore(
        DeviceSpec spec, List<HidInterfaceInfo> interfaces, RefreshReason reason,
        bool skipProbe, out bool probed)
    {
        probed = false;
        // 键盘：先看推送监听缓存（dongle 每~12s 推一帧，休眠也有），45s 内算新鲜
        if (spec.Key == "keyboard")
        {
            var fresh = KeyboardPushMonitor.TryGet(spec, 45);
            if (fresh != null) return fresh;
        }

        var candidates = interfaces.Where(i => spec.Matches(i.VendorId, i.ProductId)).ToList();

        // Percent=null 带 Hint 的读数（如 HC 离线结论）不短路协议链：
        // 暂存 bestHint 继续尝试后续协议，全部失败才用它作失败结论。
        // 例外：耳机定时短探测时 HC 单次失败即停链，不再叠加 JL/标准 HID 等往返打扰音频，
        // 失败交给退避；手动/启动仍走完整链。
        BatteryReading? bestHint = null;
        bool quickProbe = reason == RefreshReason.Timed && spec.Key is "headset" or "keyboard";
        foreach (string key in spec.ProtocolChain)
        {
            if (skipProbe || candidates.Count == 0) break;
            if (!Protocols.TryGetValue(key, out var protocol)) continue;
            bool stopChain = false;
            foreach (var iface in candidates)
            {
                BatteryReading? reading = null;
                bool attempted = false;
                try
                {
                    if (protocol.Applies(spec, iface))
                    {
                        attempted = true;
                        probed = true;
                        reading = protocol.TryRead(spec, iface, interfaces, quickProbe);
                    }
                }
                catch (Exception ex)
                {
                    // 协议异常视为该接口失败，继续下一候选（并记日志）
                    RuntimeLog.WriteException($"协议{key}({iface.VidPid})", ex);
                }
                if (reading?.Success == true) return reading;
                if (attempted && spec.Key == "keyboard" && KeyboardPushMonitor.TryGet(spec, 45) is { } pushFrame)
                    return pushFrame;
                if (reading?.Hint != null) bestHint ??= reading;
                if (quickProbe && attempted && key == "hc-battery") { stopChain = true; break; }
            }
            if (stopChain) break;
        }

        // 缓存回退：dongle 偶发不应答/耳机盒中断链/接口暂时消失时，
        // 8 小时内的最近成功值继续展示（保留原更新时间 → UI 显示“N 分钟前/HH:mm”），
        // 链路恢复后的下一次刷新自然被实时值替换。candidates 为 0 时同样走缓存。
        lock (SyncRoot)
        {
            if (LastSuccess.TryGetValue(spec.Key, out var prev) && prev.Success && prev.UpdatedAt != null
                && (DateTimeOffset.Now - prev.UpdatedAt.Value).TotalHours <= 8)
            {
                string source = prev.Source.EndsWith("（缓存）", StringComparison.Ordinal)
                    ? prev.Source : prev.Source + "（缓存）";
                return new BatteryReading
                {
                    Key = prev.Key,
                    DisplayName = prev.DisplayName,
                    Percent = prev.Percent,
                    Source = source,
                    Charge = prev.Charge,
                    UpdatedAt = prev.UpdatedAt,
                    Hint = bestHint?.Hint ?? spec.OfflineHint,
                };
            }
        }

        // 键盘冷启动窗口：首帧推送要 ~12s 才到；Tg 失败后再等推送补一帧（≤8s）
        if (spec.Key == "keyboard" && candidates.Count > 0)
        {
            var push = KeyboardPushMonitor.WaitForFresh(spec, 8000);
            if (push != null) return push;
        }

        if (spec.Key == "keyboard")
        {
            // 最后兜底：监听里的旧值（带原更新时间），上限与 8 小时缓存一致，
            // 避免把几天前的电量当当前值展示（低电量提醒另有新鲜度门槛，不会误报）。
            var stale = KeyboardPushMonitor.TryGet(spec, 8 * 3600, cached: true);
            if (stale != null) return stale;
        }

        if (skipProbe)
            return Fail(spec, "探测退避中", "耳机连续探测失败，定时探测退避中（防电音）；手动刷新可立即重试");
        if (bestHint != null) return Fail(spec, bestHint.Source, bestHint.Hint);
        if (candidates.Count == 0)
            return Fail(spec, "未找到设备接口", spec.OfflineHint is { } h ? $"{h}（接口不存在）" : "设备未插入/未识别");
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
