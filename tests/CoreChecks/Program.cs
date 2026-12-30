using System.IO.Pipes;
using BatteryTray.Core;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

try
{
    Directory.CreateDirectory(AppPaths.Dir);
    SettingsStore.Update(s => { s.MonitorKeyboard = false; return true; });
    string primary = SettingsStore.FilePath;
    File.SetLastWriteTimeUtc(primary, DateTime.UtcNow.AddMinutes(-1));
    using (File.Open(primary, FileMode.Open, FileAccess.Read, FileShare.Read))
        SettingsStore.Update(s => { s.IntervalSeconds = 91; return true; });
    SettingsStore.InvalidateCache();
    Check(SettingsStore.Load().IntervalSeconds == 91 && SettingsStore.FilePath == SettingsStore.LegacyFilePath,
        "fallback survives restart with stale primary");
    Parallel.For(0, 12, i => SettingsStore.UpsertCalibration(new() { Vid = 1, Pid = (ushort)i }));
    var snapshot = SettingsStore.Load();
    snapshot.Calibrations[0].Vid = 99;
    snapshot.LowBatteryLastAlert.Clear();
    Check(SettingsStore.Load().Calibrations.All(c => c.Vid == 1), "isolated snapshots");
    SettingsStore.InvalidateCache();
    Check(SettingsStore.Load().Calibrations.Count == 12, "parallel updates persisted");

    int rounds = 0;
    BatteryService.Updated += readings =>
    {
        rounds++;
        if (rounds <= 4) BatteryService.RefreshSync(RefreshReason.Manual);
        if (rounds == 5) BatteryService.RefreshSync(RefreshReason.Timed);
    };
    var result = BatteryService.RefreshSync();
    Check(rounds == 4 && result.Select(r => r.Key).SequenceEqual(["mouse", "headset"]), "rerun cap and device order");
    BatteryService.RefreshSync(RefreshReason.Timed);
    Check(rounds == 6 && File.ReadLines(Path.Combine(AppPaths.Dir, "runtime.log"))
        .Where(l => l.Contains("reason=")).TakeLast(2).All(l => l.Contains("reason=Timed")), "rerun priority reset");

    var tg = new BatteryTray.Protocols.DareuTgProtocol();
    var slots = new List<byte>();
    tg.QueryBattery(DeviceSpec.Keyboard, true, slot => { slots.Add(slot); return null; });
    Check(slots.SequenceEqual(new byte[] { 0x10, 0x20, 0x30, 0 }), "timed keyboard scans each slot once");
    slots.Clear();
    var retry = tg.QueryBattery(DeviceSpec.Keyboard, false, slot =>
    {
        slots.Add(slot);
        return slots.Count == 8 ? [0, 0, 0, 0, 0, 0, 0, 1, 41, 50] : null;
    });
    Check(slots.Count == 8 && retry?.Percent == 82 && retry.Charge == ChargeState.Charging,
        "full keyboard retry and level scaling");

    string name = $@"LOCAL\BatteryTray-{Guid.NewGuid():N}";
    using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
    string path = @"\\.\pipe\" + name;
    var connection = pipe.WaitForConnectionAsync();
    using (var ch = new HidChannel(path, 64, 8, needWrite: false))
    {
        if (!ch.CanRead && !ch.CanWrite) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        await connection.WaitAsync(TimeSpan.FromSeconds(3));
        for (int i = 0; i < 20; i++)
            if (ch.ReadTimeout(5) != null || ch.LastReadNullKind != 1) throw new Exception("timeout");
        var pending = Task.Run(() => ch.ReadTimeout(3000));
        await Task.Delay(50);
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        await pipe.WriteAsync(new byte[] { 1, 2, 3 });
        Check((await pending)?.SequenceEqual(new byte[] { 1, 2, 3 }) == true, "cancel, compact GC, read");
        pipe.Disconnect();
        Check(ch.ReadTimeout(500) == null && ch.LastReadNullKind != 1, "broken pipe is not timeout");
    }
    connection = pipe.WaitForConnectionAsync();
    using (var ch = new HidChannel(path, 64, 8, needRead: false))
    {
        if (!ch.CanRead && !ch.CanWrite) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        await connection.WaitAsync(TimeSpan.FromSeconds(3));
        var data = new byte[8];
        var receive = pipe.ReadExactlyAsync(data).AsTask();
        Check(ch.WriteTimeout([4, 5], 1000), $"overlapped write (error={ch.LastError})");
        await receive.WaitAsync(TimeSpan.FromSeconds(3));
        Check(data.SequenceEqual(new byte[] { 4, 5, 0, 0, 0, 0, 0, 0 }), "write padding");
        pipe.Disconnect();
    }

    KeyboardPushMonitor.EnsureStarted([]);
    Check(SpinWait.SpinUntil(() =>
    {
        using var stream = File.Open(Path.Combine(AppPaths.Dir, "runtime.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Contains("通道=0");
    }, 3000),
        "no keyboard enters backoff");
    HidEnumerator.Path = path;

    foreach (byte level in new byte[] { 81, 79 })
    {
        connection = pipe.WaitForConnectionAsync();
        if (level == 81)
        {
            KeyboardPushMonitor.EnsureStarted([
                new() { DevicePath = path, VendorId = 1, UsagePage = 0xFF00, InputReportByteLength = 64 },
                HidEnumerator.KeyboardInterface()
            ]);
        }
        await connection.WaitAsync(TimeSpan.FromSeconds(6));
        Check(HidEnumerator.Scans == (level == 81 ? 0 : 1),
            level == 81 ? "snapshot wakes backoff without extra scan" : "standalone rescan after disconnect");
        var wait = Task.Run(() => KeyboardPushMonitor.WaitForFresh(DeviceSpec.Keyboard, 3000));
        await Task.Delay(50);
        await pipe.WriteAsync(new byte[] { 4, 7, 1, 1, 0, level });
        Check((await wait)?.Percent == level, level == 81 ? "push wakes waiter" : "reconnect at same path");
        Check(tg.QueryBattery(DeviceSpec.Keyboard, true, _ => throw new Exception("unexpected query"))?.Percent == level,
            "fresh push skips slot queries");
        pipe.Disconnect();
        Check(SpinWait.SpinUntil(() => KeyboardPushMonitor.TryGet(DeviceSpec.Keyboard, 45) == null, 2000)
            && KeyboardPushMonitor.TryGet(DeviceSpec.Keyboard, 3600, cached: true)?.Percent == level,
            "disconnected reading available only as cache");
    }
}
finally
{
    Directory.Delete(AppPaths.Root, recursive: true);
}

// 测试隔离配置和设备枚举，实际 I/O 仅访问本进程创建的命名管道。
namespace BatteryTray.Core
{
    internal static class AppPaths
    {
        public static readonly string Root = Directory.CreateTempSubdirectory("BatteryTrayChecks-").FullName;
        public static string Dir => Path.Combine(Root, "app");
        public static string LocalDataDir => Path.Combine(Root, "local");
    }

    internal static class HidEnumerator
    {
        public static string Path = "";
        public static List<HidInterfaceInfo> EnumerateForDevices(IEnumerable<DeviceSpec> specs) => [];
        public static int Scans;
        public static HidInterfaceInfo KeyboardInterface() => new()
        {
            DevicePath = Path, VendorId = DeviceSpec.Keyboard.VendorId, ProductId = DeviceSpec.Keyboard.ProductId,
            UsagePage = 0xFF00, InputReportByteLength = 64
        };
        public static List<HidInterfaceInfo> EnumerateForDevice(ushort vid, ushort pid)
        {
            Interlocked.Increment(ref Scans);
            return [KeyboardInterface()];
        }
    }
}
