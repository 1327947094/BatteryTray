using System.Runtime.InteropServices;
using System.Text;
using BatteryTray.Core;
using BatteryTray.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BatteryTray;

public sealed partial class DebugWindow : Window
{
    private bool _allowClose;
    private List<HidInterfaceInfo> _interfaces = new();
    private int _listenStopFlag;

    public DebugWindow()
    {
        InitializeComponent();
        Title = "HID 调试版";
        Closed += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Handled = true;
                try { AppWindow.Hide(); } catch { }
            }
        };
        ReloadList();
    }

    public void AllowCloseOnExit() => _allowClose = true;

    /// <summary>电池刷新结果（追加到日志一行）；隐藏时跳过，重新显示时由 App 补投最新一轮。</summary>
    public void OnBatteryUpdate(IReadOnlyList<BatteryReading> readings)
    {
        if (!AppWindow.IsVisible) return;
        foreach (var r in readings)
            Log($"[电量] {r.DisplayName}: {r.PercentText} ({r.Source})");
    }

    // ---------------- 列表 ----------------

    private void ReloadList()
    {
        Task.Run(() =>
        {
            var list = HidEnumerator.EnumerateAll();
            DispatcherQueue.TryEnqueue(() =>
            {
                _interfaces = list;
                DeviceList.ItemsSource = list.Select(i => new Item(i)).ToList();
                SummaryText.Text = $"{list.Count} 个 HID 接口";
            });
        });
    }

    private sealed class Item
    {
        public HidInterfaceInfo Info { get; }
        public string Display { get; }
        public Item(HidInterfaceInfo i)
        {
            Info = i;
            Display = $"{i.VidPid}  {i.UsagePage:X4}/{i.Usage:X4}  in{i.InputReportByteLength} out{i.OutputReportByteLength} f{i.FeatureReportByteLength}  {i.Product ?? "?"}";
        }
    }

    private HidInterfaceInfo? Selected =>
        (DeviceList.SelectedItem as Item)?.Info;

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var i = Selected;
        if (i == null) { DetailText.Text = ""; return; }
        DetailText.Text =
            $"路径: {i.DevicePath}\r\n厂商={i.Manufacturer ?? "-"}  产品={i.Product ?? "-"}  序列={i.Serial ?? "-"}  " +
            $"VID:PID={i.VidPid}  Version={i.Version:X4}\r\n" +
            $"UsagePage={i.UsagePage:X4} Usage={i.Usage:X4}  Input={i.InputReportByteLength} Output={i.OutputReportByteLength} Feature={i.FeatureReportByteLength}  系统独占={i.IsSystemExclusiveTopLevel}";
    }

    private void RefreshList_Click(object sender, RoutedEventArgs e) => ReloadList();

    // ---------------- 探测 ----------------

    private void DumpFeature_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        if (i.FeatureReportByteLength == 0) throw new InvalidOperationException("无 Feature Report");
        using var h = OpenAccess0(i);

        for (int rid = 0; rid <= 31; rid++)
        {
            var buf = new byte[i.FeatureReportByteLength];
            buf[0] = (byte)rid;
            bool ok = HidNative.HidD_GetFeature(h, buf, (uint)buf.Length);
            if (!ok) continue;
            bool nonzero = buf.Skip(1).Any(b => b != 0);
            if (nonzero || rid == 0)
                Log($"FEAT[{rid}] OK {Hex(buf)}");
        }
    });

    private void ProbeIds_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        // 输入侧：能读就直接嗅探一帧；特征侧：逐 ID 打 GetFeature 返回码
        if (i.InputReportByteLength > 0 && !i.IsSystemExclusiveTopLevel)
        {
            using var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: true, needWrite: false);
            var resp = ch.ReadTimeout(500);
            Log(resp != null ? $"INPUT(500ms) {Hex(resp)}" : "INPUT(500ms) 超时");
        }
        if (i.FeatureReportByteLength > 0)
        {
            using var h = OpenAccess0(i);
            for (int rid = 0; rid <= 31; rid++)
            {
                var buf = new byte[i.FeatureReportByteLength];
                buf[0] = (byte)rid;
                bool ok = HidNative.HidD_GetFeature(h, buf, (uint)buf.Length);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                Log($"FEAT id={rid}: {(ok ? "OK" : $"FAIL({err})")} {Hex(buf)}");
            }
        }
        if (i.OutputReportByteLength > 0)
        {
            using var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: false, needWrite: true);
            var okIds = new List<int>();
            for (int rid = 0; rid <= 255; rid++)
            {
                var buf = new byte[i.OutputReportByteLength];
                buf[0] = (byte)rid;
                if (ch.WriteTimeout(buf, 50)) okIds.Add(rid);
            }
            Log($"OUTPUT 可写 ReportID: [{string.Join(",", okIds)}] lastErr={ch.LastError}");
        }
    });

    private void ReadInput_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        if (i.InputReportByteLength == 0) throw new InvalidOperationException("无输入报告");
        using var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: true, needWrite: false);
        if (!ch.CanRead) throw new InvalidOperationException($"读句柄打开失败（系统独占？）");
        var resp = ch.ReadTimeout(1000);
        Log(resp != null ? $"INPUT {Hex(resp)}" : "INPUT 超时(1000ms)");
    });

    private async void ListenBtn_Click(object sender, RoutedEventArgs e)
    {
        var i = Selected;
        if (i == null) { Log("先选择接口"); return; }
        if (i.InputReportByteLength == 0) { Log("该接口无输入"); return; }
        ListenBtn.IsEnabled = false;
        int gen = ++_listenStopFlag;
        await Task.Run(() =>
        {
            using var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: true, needWrite: false);
            if (!ch.CanRead) { DispatcherQueue.TryEnqueue(() => Log("读句柄打开失败")); return; }
            var until = DateTime.UtcNow.AddSeconds(10);
            int n = 0;
            while (DateTime.UtcNow < until && gen == _listenStopFlag)
            {
                var resp = ch.ReadTimeout(200);
                if (resp != null)
                {
                    n++;
                    string hex = Hex(resp);
                    DispatcherQueue.TryEnqueue(() => Log($"IN #{n} {hex}"));
                }
            }
            DispatcherQueue.TryEnqueue(() => Log($"监听结束，共 {n} 帧"));
        });
        ListenBtn.IsEnabled = true;
    }

    // ---------------- 命令发送 ----------------

    private byte[] ParseHex()
    {
        var text = CmdHexBox.Text ?? "";
        var parts = text.Split(new[] { ' ', ',', '-', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<byte>();
        foreach (var p in parts)
        {
            if (!byte.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                throw new FormatError($"非法 hex: {p}");
            list.Add(b);
        }
        if (list.Count == 0) throw new FormatError("命令为空");
        return list.ToArray();
    }

    private sealed class FormatError : Exception { public FormatError(string m) : base(m) { } }

    private void SendFeature_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        if (i.FeatureReportByteLength == 0) throw new InvalidOperationException("无 Feature");
        var frame = ParseHex();
        using var h = OpenAccess0(i);
        var buf = new byte[i.FeatureReportByteLength];
        Array.Copy(frame, buf, Math.Min(frame.Length, buf.Length));
        bool ok = HidNative.HidD_SetFeature(h, buf, (uint)buf.Length);
        int err = ok ? 0 : Marshal.GetLastWin32Error();
        Log($"SetFeature {(ok ? "OK" : $"FAIL({err})")} 发送={Hex(buf)}");
    });

    private void GetFeature_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        if (i.FeatureReportByteLength == 0) throw new InvalidOperationException("无 Feature");
        using var h = OpenAccess0(i);
        var buf = new byte[i.FeatureReportByteLength];
        var frame = TryParseHexOrNull();
        if (frame != null) Array.Copy(frame, buf, Math.Min(frame.Length, buf.Length));
        bool ok = HidNative.HidD_GetFeature(h, buf, (uint)buf.Length);
        int err = ok ? 0 : Marshal.GetLastWin32Error();
        Log($"GetFeature {(ok ? "OK" : $"FAIL({err})")} {Hex(buf)}");
    });

    private void SendOutput_Click(object sender, RoutedEventArgs e) => RunIo(() =>
    {
        var i = Selected ?? throw new InvalidOperationException("先选择接口");
        if (i.OutputReportByteLength == 0) throw new InvalidOperationException("无输出报告");
        var frame = ParseHex();
        using var ch = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: false, needWrite: true);
        if (!ch.CanWrite) throw new InvalidOperationException("写句柄打开失败");
        bool ok = ch.WriteTimeout(frame, 500);
        Log($"Write {(ok ? "OK" : $"FAIL(err={ch.LastError})")}");
        // 写完顺带读一帧
        using var chR = new HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: true, needWrite: false);
        if (chR.CanRead)
        {
            var resp = chR.ReadTimeout(800);
            Log(resp != null ? $"  回复 {Hex(resp)}" : "  回复超时(800ms)");
        }
    });

    private byte[]? TryParseHexOrNull()
    {
        try { return ParseHex(); } catch { return null; }
    }

    // ---------------- 模板 ----------------

    private void TplHc_Click(object sender, RoutedEventArgs e)
        => CmdHexBox.Text = "D0 35 BB 03 01 " + string.Join(" ", Enumerable.Repeat("00", 59));

    private void TplJm_Click(object sender, RoutedEventArgs e)
    {
        // [08][04][00×14][ck] —— ck=(0x55-Σ[0..15])&0xFF
        var b = new byte[17];
        b[0] = 0x08; b[1] = 0x04;
        int sum = 0; for (int k = 0; k < 16; k++) sum += b[k];
        b[16] = (byte)((0x155 - sum) & 0xFF);
        CmdHexBox.Text = Hex(b);
    }

    private void TplAtk_Click(object sender, RoutedEventArgs e)
    {
        var b = new byte[64];
        byte[] head = { 0x08, 0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01 };
        Array.Copy(head, b, head.Length);
        CmdHexBox.Text = Hex(b);
    }

    private void TplJl_Click(object sender, RoutedEventArgs e)
    {
        var b = BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(1);
        CmdHexBox.Text = Hex(b);
    }

    // ---------------- 标定 ----------------

    private void SaveCal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var i = Selected ?? throw new InvalidOperationException("先选择接口");
            var cal = new CalibrationEntry
            {
                Vid = i.VendorId,
                Pid = i.ProductId,
                ReportId = int.Parse(CalRidBox.Text.Trim()),
                ByteIndex = int.Parse(CalIdxBox.Text.Trim()),
                Multiplier = double.Parse(CalMulBox.Text.Trim(), System.Globalization.CultureInfo.InvariantCulture),
            };
            SettingsStore.UpsertCalibration(cal);
            Log($"已保存标定 {cal.Vid:X4}:{cal.Pid:X4} rid={cal.ReportId} idx={cal.ByteIndex} ×{cal.Multiplier}");
            Log("提示：标定走协议链最后一环 manual；请确保该设备此前协议都读不到时才会用到。");
        }
        catch (Exception ex)
        {
            Log($"保存失败: {ex.Message}");
        }
    }

    // ---------------- 工具 ----------------

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenAccess0(HidInterfaceInfo i)
    {
        var h = KernelNative.CreateFileW(i.DevicePath, 0,
            KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw new InvalidOperationException($"打开失败 err={e}"); }
        return h;
    }

    private void RunIo(Action action)
    {
        Task.Run(() =>
        {
            try { action(); }
            catch (Exception ex) { DispatcherQueue.TryEnqueue(() => Log($"错误: {ex.Message}")); }
        });
    }

    private static string Hex(byte[] buf) => string.Join(" ", buf.Select(b => b.ToString("X2")));

    private void Log(string line)
    {
        string stamp = DateTime.Now.ToString("HH:mm:ss");
        LogBox.Text = $"[{stamp}] {line}\r\n" + LogBox.Text;
        var lines = LogBox.Text.Split(new[] { "\r\n" }, StringSplitOptions.None);
        if (lines.Length > 400)
            LogBox.Text = string.Join("\r\n", lines.Take(400));
    }
}
