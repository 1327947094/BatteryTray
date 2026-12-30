using System.Runtime.InteropServices;
using BatteryTray.Assets;
using BatteryTray.Core;
using BatteryTray.Native;
using Microsoft.UI.Dispatching;

namespace BatteryTray.Tray;

/// <summary>
/// 单托盘图标：
/// - 图标内容随电量刷新重绘；每 3 秒轮播显示各设备（轮播不触发 HID 读取）
/// - 左键单击(去抖确认) → 弹出托盘弹窗；左键双击 → 主界面；右键 → 弹窗
/// - SetTimer 驱动：1=按设定间隔刷新 2=3s轮播 3=单双击去抖
/// </summary>
public sealed class TrayThread
{
    public static TrayThread? Instance { get; private set; }

    private Thread? _thread;
    private IntPtr _hwnd;
    private volatile bool _stopping;
    private DispatcherQueue? _uiDispatcher;
    private int _intervalMs;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ManualResetEventSlim _exited = new(false);

    private User32Native.WndProc? _wndProcDelegate;
    // 每个受监控设备仅保留最近一张图，所有权归托盘线程。
    private readonly Dictionary<string, (int? Percent, ChargeState Charge, int Size, IntPtr Handle)> _icons = new();
    private bool _iconAdded;
    private string? _lastIconKey;       // 上次成功绘制的图标键，未变化跳过重绘
    private static readonly uint TaskbarCreatedMsg =
        User32Native.RegisterWindowMessageW("TaskbarCreated");
    private int _displayIndex;          // 轮播索引
    private bool _startupRefreshPending = true; // 首轮 WM_APP_REFRESH 按启动长等待，其后按手动
    private User32Native.POINT _clickPoint;

    private const uint WM_TRAY_CALLBACK = 0x8411;
    private const int ROTATE_TIMER_ID = 2;
    private const int CLICK_DEBOUNCE_ID = 3;
    private const uint ROTATE_MS = 10 * 60 * 1000; // 10 分钟轮播一次
    private const uint CLICK_DEBOUNCE_MS = 260;
    private const int U_ID = 1;

    public IntPtr WindowHandle => _hwnd;

    public static TrayThread Start(DispatcherQueue uiDispatcher, int intervalMs)
    {
        var t = new TrayThread
        {
            _uiDispatcher = uiDispatcher,
            _intervalMs = intervalMs,
        };
        Instance = t;
        t._thread = new Thread(t.ThreadProc) { IsBackground = false, Name = "BatteryTray.Tray" };
        t._thread.SetApartmentState(ApartmentState.STA);
        t._thread.Start();
        if (!t._ready.Wait(5000))
            throw new TimeoutException("托盘窗口创建超时");
        return t;
    }

    public void StopBlocking()
    {
        if (_stopping) { _exited.Wait(4000); return; }
        _stopping = true;
        if (_hwnd != IntPtr.Zero)
            User32Native.PostMessageW(_hwnd, TrayMessages.WM_APP_SHUTDOWN, IntPtr.Zero, IntPtr.Zero);
        if (!_exited.Wait(5000))
        {
            try { DeleteIcon(); } catch { }
        }
        _thread?.Join(1000);
        Instance = null;
    }

    public void RequestRefresh() => PostSelf(TrayMessages.WM_APP_REFRESH);

    public void SetInterval(int ms) => PostSelf(TrayMessages.WM_APP_SET_INTERVAL, new IntPtr(ms));

    private void PostSelf(int msg, IntPtr? wParam = null)
    {
        var h = _hwnd;
        if (h != IntPtr.Zero)
            User32Native.PostMessageW(h, (uint)msg, wParam ?? IntPtr.Zero, IntPtr.Zero);
    }

    private void ThreadProc()
    {
        try
        {
            _wndProcDelegate = WndProc;
            var wc = new User32Native.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<User32Native.WNDCLASSEXW>(),
                style = User32Native.CS_DBLCLKS, // 需要 WM_LBUTTONDBLCLK
                lpfnWndProc = _wndProcDelegate,
                hInstance = User32Native.GetModuleHandleW(null),
                lpszClassName = TrayMessages.WindowClassName,
                hCursor = User32Native.LoadCursorW(IntPtr.Zero, new IntPtr(User32Native.IDC_ARROW)),
            };
            if (User32Native.RegisterClassExW(ref wc) == 0)
            {
                int err = Marshal.GetLastWin32Error();
                Native.ConsoleHelper.WriteLine($"[tray] RegisterClass err={err}");
                if (err != 1410) { _ready.Set(); return; }
            }

            _hwnd = User32Native.CreateWindowExW(0, TrayMessages.WindowClassName, "BatteryTray Tray",
                0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Native.ConsoleHelper.WriteLine($"[tray] CreateWindow err={Marshal.GetLastWin32Error()}");
                _ready.Set();
                return;
            }
            Native.ConsoleHelper.WriteLine($"[tray] hwnd=0x{_hwnd.ToInt64():X}");

            UpdateIcon();
            User32Native.SetTimer(_hwnd, new IntPtr(TrayMessages.TIMER_ID), (uint)_intervalMs, IntPtr.Zero);
            User32Native.SetTimer(_hwnd, new IntPtr(ROTATE_TIMER_ID), ROTATE_MS, IntPtr.Zero);
            PostSelf(TrayMessages.WM_APP_REFRESH);
            _ready.Set();

            while (User32Native.GetMessageW(out User32Native.MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                User32Native.TranslateMessage(ref msg);
                User32Native.DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            // 托盘线程异常 = “应用几分钟后退出”的头号嫌疑：必须落盘
            Native.ConsoleHelper.WriteLine($"[tray线程异常] {ex}");
        }
        finally
        {
            DeleteIcon();
            foreach (var icon in _icons.Values) TrayArt.Destroy(icon.Handle);
            _icons.Clear();
            _hwnd = IntPtr.Zero;
            _exited.Set();
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            return WndProcCore(hWnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            // 原生回调中的托管异常会直接杀进程：兜住并记日志
            Native.ConsoleHelper.WriteLine($"[tray消息异常] msg=0x{msg:X} {ex}");
            try { return User32Native.DefWindowProcW(hWnd, msg, wParam, lParam); }
            catch { return IntPtr.Zero; }
        }
    }

    private IntPtr WndProcCore(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // Explorer 重启：托盘图标已被系统清除，强制重加（绕过未变化跳过）
        if (TaskbarCreatedMsg != 0 && msg == TaskbarCreatedMsg)
        {
            _iconAdded = false;
            _lastIconKey = null;
            UpdateIcon(force: true);
            return IntPtr.Zero;
        }
        switch (msg)
        {
            case (uint)TrayMessages.WM_APP_REFRESH:
                // 首轮是启动刷新（长等待等耳机链路），其后是用户手动刷新（同样长等待、不受退避限制）
                KickRefresh(_startupRefreshPending ? RefreshReason.Startup : RefreshReason.Manual);
                _startupRefreshPending = false;
                return IntPtr.Zero;

            case (uint)TrayMessages.WM_APP_SET_INTERVAL:
                _intervalMs = (int)wParam.ToInt64();
                if (hWnd != IntPtr.Zero)
                {
                    User32Native.KillTimer(hWnd, new IntPtr(TrayMessages.TIMER_ID));
                    User32Native.SetTimer(hWnd, new IntPtr(TrayMessages.TIMER_ID), (uint)Math.Max(1000, _intervalMs), IntPtr.Zero);
                }
                return IntPtr.Zero;

            case User32Native.WM_TIMER:
                switch (wParam.ToInt64())
                {
                    case TrayMessages.TIMER_ID:
                        KickRefresh(RefreshReason.Timed);
                        break;
                    case ROTATE_TIMER_ID:
                        _displayIndex++;
                        UpdateIcon();
                        if (Native.ConsoleHelper.DebugEnabled)
                        {
                            var rs = BatteryService.Last;
                            if (rs.Count > 0)
                            {
                                int i = ((_displayIndex % rs.Count) + rs.Count) % rs.Count;
                                Native.ConsoleHelper.WriteDebug($"[tray] rotate → {rs[i].DisplayName} {rs[i].PercentText} {rs[i].ChargeText}");
                            }
                        }
                        break;
                    case CLICK_DEBOUNCE_ID:
                        // 单击确认（期间没有双击）→ 在托盘图标正上方弹弹窗
                        User32Native.KillTimer(hWnd, new IntPtr(CLICK_DEBOUNCE_ID));
                        var iconRect = GetIconRectSafe();
                        var cpt = _clickPoint;
                        _uiDispatcher?.TryEnqueue(() =>
                        {
                            try { App.Instance?.ShowPopup(iconRect, (cpt.x, cpt.y)); } catch { }
                        });
                        break;
                }
                return IntPtr.Zero;

            case (uint)TrayMessages.WM_APP_UPDATE_ICONS:
                UpdateIcon();
                return IntPtr.Zero;

            case (uint)TrayMessages.WM_APP_SHOW_PANEL:
                _uiDispatcher?.TryEnqueue(() =>
                {
                    try { App.Instance?.ShowMainWindow(); } catch { }
                });
                return IntPtr.Zero;

            case (uint)TrayMessages.WM_APP_SHUTDOWN:
                User32Native.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case User32Native.WM_DESTROY:
                User32Native.KillTimer(hWnd, new IntPtr(TrayMessages.TIMER_ID));
                User32Native.KillTimer(hWnd, new IntPtr(ROTATE_TIMER_ID));
                User32Native.KillTimer(hWnd, new IntPtr(CLICK_DEBOUNCE_ID));
                DeleteIcon();
                User32Native.PostQuitMessage(0);
                return IntPtr.Zero;

            case WM_TRAY_CALLBACK:
                int mouseMsg = (int)lParam.ToInt64();
                switch (mouseMsg)
                {
                    case User32Native.WM_LBUTTONUP:
                        User32Native.GetCursorPos(out _clickPoint);
                        // 去抖：等双击；期间若来 DBLCLK 会被取消
                        User32Native.SetTimer(hWnd, new IntPtr(CLICK_DEBOUNCE_ID), CLICK_DEBOUNCE_MS, IntPtr.Zero);
                        break;
                    case User32Native.WM_LBUTTONDBLCLK:
                        User32Native.KillTimer(hWnd, new IntPtr(CLICK_DEBOUNCE_ID));
                        _uiDispatcher?.TryEnqueue(() =>
                        {
                            try { App.Instance?.ShowMainWindow(); } catch { }
                        });
                        break;
                    case User32Native.WM_RBUTTONUP:
                        // 右键 → 主界面（按新交互规范）
                        _uiDispatcher?.TryEnqueue(() =>
                        {
                            try { App.Instance?.ShowMainWindow(); } catch { }
                        });
                        break;

                    case ShellNative.NIN_BALLOONUSERCLICK:
                        // 点击系统通知 → 打开主界面
                        _uiDispatcher?.TryEnqueue(() =>
                        {
                            try { App.Instance?.ShowMainWindow(); } catch { }
                        });
                        break;
                }
                return IntPtr.Zero;
        }

        return User32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void KickRefresh(RefreshReason reason)
    {
        if (_stopping) return;
        Task.Run(() =>
        {
            try
            {
                var readings = BatteryService.RefreshSync(reason);
                var disp = _uiDispatcher;
                disp?.TryEnqueue(() =>
                {
                    try
                    {
                        App.Instance?.MainWindow?.Render(readings);
                        App.Instance?.Popup?.Render(readings);
                        App.Instance?.DebugWindow?.OnBatteryUpdate(readings);
                    }
                    catch (Exception ex) { Core.RuntimeLog.WriteException("UI刷新渲染", ex); }
                });
                PostSelf(TrayMessages.WM_APP_UPDATE_ICONS);
            }
            catch (Exception ex)
            {
                Core.RuntimeLog.WriteException("刷新任务", ex);
            }
        });
    }

    // ---------------- 图标（单图标 + 轮播） ----------------

    private void UpdateIcon(bool force = false)
    {
        if (_hwnd == IntPtr.Zero || _stopping) return;

        var readings = BatteryService.Last;
        BatteryReading? cur = null;
        string glyphKey = "mouse";
        if (readings.Count > 0)
        {
            int idx = ((_displayIndex % readings.Count) + readings.Count) % readings.Count;
            cur = readings[idx];
            glyphKey = cur.Key;
        }
        else
        {
            var specs = BatteryService.MonitoredSpecs();
            if (specs.Count > 0)
            {
                int idx = ((_displayIndex % specs.Count) + specs.Count) % specs.Count;
                glyphKey = specs[idx].Key;
            }
        }

        int dpi = (int)User32Native.GetDpiForWindow(_hwnd);
        int px = Math.Max(48, (int)Math.Round(48.0 * dpi / 96.0)); // 图标再大一点（底稿48）

        // tooltip：所有设备电量一览（≤127 字符）
        string tip = BuildFullTooltip(readings);

        // 键未变化且图标已在托盘 → 跳过重绘与 NIM_MODIFY
        string iconKey = $"{glyphKey}|{cur?.Percent}|{cur?.Charge}|{px}|{tip}";
        if (!force && _iconAdded && iconKey == _lastIconKey) return;

        var charge = cur?.Charge ?? ChargeState.Unknown;
        if (!_icons.TryGetValue(glyphKey, out var cached) || cached.Percent != cur?.Percent
            || cached.Charge != charge || cached.Size != px)
        {
            var glyph = AssetStore.TryGetGlyph(AssetStore.GlyphFile(glyphKey));
            var next = TrayArt.DrawDeviceIcon(cur?.Percent, charge, glyph, px);
            if (next == IntPtr.Zero) return;
            if (cached.Handle != IntPtr.Zero) TrayArt.Destroy(cached.Handle);
            cached = (cur?.Percent, charge, px, next);
            _icons[glyphKey] = cached;
        }
        IntPtr hIcon = cached.Handle;

        var data = new ShellNative.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<ShellNative.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = U_ID,
            uFlags = ShellNative.NIF_ICON | ShellNative.NIF_TIP | ShellNative.NIF_MESSAGE,
            uCallbackMessage = WM_TRAY_CALLBACK,
            hIcon = hIcon,
            szTip = tip.Length > 127 ? tip[..127] : tip,
            szInfo = "",
            szInfoTitle = "",
        };

        bool ok = _iconAdded && ShellNative.Shell_NotifyIconW(ShellNative.NIM_MODIFY, ref data);
        if (!ok)
        {
            bool added = ShellNative.Shell_NotifyIconW(ShellNative.NIM_ADD, ref data);
            int addErr = added ? 0 : Marshal.GetLastWin32Error();
            Native.ConsoleHelper.WriteLine($"[tray] NIM_ADD={added} err={addErr} uID={U_ID} hwnd=0x{_hwnd.ToInt64():X}");
            _iconAdded = added;
            ok = added;
        }
        // 只有成功才记键；添加/修改失败时清键，下次 UpdateIcon 强制重试
        _lastIconKey = ok ? iconKey : null;
    }

    /// <summary>
    /// 弹 Windows 系统通知（托盘气泡 NIF_INFO + 警告图标，Win10/11 按系统通知样式显示并进通知中心）。
    /// 注意：Win11 上 hBalloonIcon/NIIF_USER 自定义通知图标会报 ERROR_NOT_FOUND(1462)，故用系统警告图标。
    /// </summary>
    public void ShowSystemNotification(string title, string text, string deviceKey)
    {
        if (_hwnd == IntPtr.Zero || _stopping) return;
        string t = title.Length > 63 ? title[..63] : title;
        string info = text.Length > 250 ? text[..250] : text;
        var data = new ShellNative.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<ShellNative.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = U_ID,
            uFlags = ShellNative.NIF_INFO,
            dwInfoFlags = ShellNative.NIIF_WARNING,
            szInfo = info,
            szInfoTitle = t,
            szTip = "",
        };
        bool ok = ShellNative.Shell_NotifyIconW(ShellNative.NIM_MODIFY, ref data);
        int err = ok ? 0 : Marshal.GetLastWin32Error();
        Native.ConsoleHelper.WriteLine($"[tray] 通知 NIM_MODIFY={ok} err={err}");
    }

    /// <summary>取托盘图标屏幕矩形；失败返回全0。</summary>
    public (int x, int y, int w, int h) GetIconRectSafe()
    {
        try
        {
            var id = new ShellNative.NOTIFYICONIDENTIFIER
            {
                cbSize = (uint)Marshal.SizeOf<ShellNative.NOTIFYICONIDENTIFIER>(),
                hWnd = _hwnd,
                uID = U_ID,
            };
            if (ShellNative.Shell_NotifyIconGetRect(ref id, out var r) == 0 && r.Right > r.Left)
                return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        catch { }
        return (0, 0, 0, 0);
    }

    /// <summary>tooltip：全部设备电量（悬停显示）。</summary>
    private static string BuildFullTooltip(IReadOnlyList<BatteryReading> readings)
    {
        if (readings.Count == 0) return "无线外设电量：等待数据…";
        var sb = new System.Text.StringBuilder();
        foreach (var r in readings)
        {
            string line = r.Success
                ? $"{r.DisplayName}：{r.Percent}%{(r.ChargeText.Length > 0 ? "（" + r.ChargeText + "）" : "")}"
                : $"{r.DisplayName}：未读取";
            if (sb.Length + line.Length + 1 > 124) break;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }

    private void DeleteIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_iconAdded)
        {
            var data = new ShellNative.NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<ShellNative.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = U_ID,
                szTip = "", szInfo = "", szInfoTitle = "",
            };
            ShellNative.Shell_NotifyIconW(ShellNative.NIM_DELETE, ref data);
            _iconAdded = false;
            _lastIconKey = null;
        }
    }
}
