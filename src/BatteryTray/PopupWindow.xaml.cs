using BatteryTray.Assets;
using BatteryTray.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace BatteryTray;

/// <summary>托盘弹窗（还原 ui\托盘弹窗.png）：单击托盘图标弹出于光标上方。</summary>
public sealed partial class PopupWindow : Window
{
    private bool _allowClose;
    private bool _wasActive;
    private DateTime _shownAt = DateTime.MinValue;
    private const int RowHeight = 116;
    private const int WidthDip = 560;

    /// <summary>窗口 DPI 缩放（DIP→物理）。AppWindow.Resize/Move 用物理像素。</summary>
    private double Scale()
    {
        try
        {
            var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
            uint dpi = Native.User32Native.GetDpiForWindow(h);
            return dpi >= 96 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }

    public PopupWindow()
    {
        InitializeComponent();
        Title = "托盘弹窗";

        Closed += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Handled = true;
                Hide();
            }
        };

        // 点击弹窗以外区域（失焦）→ 自动关闭。
        // _wasActive 或显示超过 400ms 后的任何 Deactivated 都关闭：
        // 托盘拉起的窗口可能因前台锁定拿不到“激活”事件，不能只依赖 _wasActive。
        Activated += (_, args) =>
        {
            string st = args.WindowActivationState.ToString();
            if (st is "Activated" or "Active")
            {
                _wasActive = true;
                return;
            }
            if (st == "Deactivated")
            {
                if (_wasActive || (DateTime.UtcNow - _shownAt).TotalMilliseconds > 400)
                    Hide();
            }
        };

        try
        {
            var presenter = (OverlappedPresenter)AppWindow.Presenter;
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        catch { }

        try { AppWindow.IsShownInSwitchers = false; } catch { }

        _ = InitAssetsAsync();
        Render(BatteryService.Last);
    }

    public void AllowCloseOnExit() => _allowClose = true;

    private async Task InitAssetsAsync()
    {
        var img = await AssetStore.GetImageAsync("app-icon.png");
        if (img != null) AppIconImage.Source = img;
    }

    /// <summary>显示在托盘图标正上方：弹窗水平中心对齐图标中心，底边贴图标顶部留8px；
    /// 全程钳制在主工作区（非隐藏区域）内，越界时翻转到图标下方或平移。</summary>
    public void ShowAboveIcon(int iconX, int iconY, int iconW, int iconH)
    {
        _wasActive = false;
        _shownAt = DateTime.UtcNow;
        Render(BatteryService.Last, force: true);

        // Render 已按 DIP→物理 定好窗口尺寸（物理像素）
        var sz = AppWindow.Size;
        int w = sz.Width, h = sz.Height;

        // 工作区：优先图标所在屏，失败退回主屏
        RectInt32 work;
        try
        {
            var area = DisplayArea.GetFromRect(new RectInt32(iconX, iconY, Math.Max(1, iconW), Math.Max(1, iconH)), DisplayAreaFallback.Nearest);
            work = area.WorkArea;
        }
        catch
        {
            work = DisplayArea.Primary.WorkArea;
        }

        // 水平：图标中心 - 弹窗宽/2
        int x = iconX + iconW / 2 - w / 2;
        // 垂直：图标正上方 8px
        int y = iconY - h - 8;

        // 边界判断：完整放入工作区
        if (y < work.Y + 8)
        {
            // 上方放不下 → 改放图标下方
            y = iconY + iconH + 8;
            if (y + h > work.Y + work.Height - 8)
                y = Math.Max(work.Y + 8, work.Y + work.Height - h - 8);
        }
        if (x + w > work.X + work.Width - 8) x = work.X + work.Width - w - 8;
        if (x < work.X + 8) x = work.X + 8;
        if (y < work.Y + 8) y = work.Y + 8;
        if (y + h > work.Y + work.Height - 8) y = work.Y + work.Height - h - 8;

        AppWindow.Move(new PointInt32(x, y));
        this.Activate();
        Native.WindowHelper.BringToFront(this);

        // 二次校准：布局/字体稳定后再按实测内容高度收一次
        DispatcherQueue.TryEnqueue(() =>
        {
            try { Render(BatteryService.Last, force: true); } catch { }
        });
    }

    /// <summary>光标附近显示（托盘图标矩形取不到时的兜底）。</summary>
    public void ShowAt(int cursorX, int cursorY)
    {
        _wasActive = false;
        _shownAt = DateTime.UtcNow;
        Render(BatteryService.Last, force: true);

        var sz = AppWindow.Size;
        int w = sz.Width, h = sz.Height;

        RectInt32 work;
        try
        {
            var area = DisplayArea.GetFromRect(new RectInt32(cursorX, cursorY, 1, 1), DisplayAreaFallback.Nearest);
            work = area.WorkArea;
        }
        catch
        {
            work = DisplayArea.Primary.WorkArea;
        }

        int x = cursorX - w + 44;
        if (x + w > work.X + work.Width - 8) x = work.X + work.Width - w - 8;
        if (x < work.X + 8) x = work.X + 8;

        int y = cursorY - h - 14;
        if (y < work.Y + 8) y = Math.Min(cursorY + 28, work.Y + work.Height - h - 8);
        if (y + h > work.Y + work.Height - 8) y = work.Y + work.Height - h - 8;

        AppWindow.Move(new PointInt32(x, y));
        this.Activate();
        Native.WindowHelper.BringToFront(this);
    }

    public void Hide()
    {
        try { AppWindow.Hide(); } catch { }
    }

    /// <summary>兜底高度（未完成布局测量时用）：把行边距/分隔线算进去。</summary>
    private static int FallbackHeight(int deviceCount)
        => 12 + 44 + 8 + Math.Max(1, deviceCount) * (RowHeight + 12 + 5) + 14;

    /// <summary>内容刚好放下（返回 DIP 高度）；超过主工作区 70% 时封顶并启用滚动条。</summary>
    private (int heightDip, bool scroll) CalcSizeFromContent(int deviceCount)
    {
        double scale = Scale();
        int capDip;
        try
        {
            // DisplayArea.WorkArea 为物理像素 → 换算 DIP 再取 70%
            capDip = (int)(DisplayArea.Primary.WorkArea.Height / scale * 0.70);
        }
        catch { capDip = 900; }
        capDip = Math.Max(300, capDip);

        int desired;
        double headerH = HeaderRow.ActualHeight;
        double listH = 0;
        try
        {
            // 关键：不能用 ActualHeight（ScrollViewer Disabled 时按视口约束会被低估），
            // 对 RowsPanel 直接 Measure(无穷高) 拿真实内容高度。
            double contentW = RowsScroll.ActualWidth > 0 ? RowsScroll.ActualWidth : 528;
            RowsPanel.Measure(new Windows.Foundation.Size(contentW, double.PositiveInfinity));
            listH = RowsPanel.DesiredSize.Height;
        }
        catch { }

        if (headerH > 0 && listH > 0)
        {
            // RootGrid: Padding 上12 下14 + RowSpacing 8；+8 安全余量（分隔线/亚像素）
            desired = (int)Math.Ceiling(12 + headerH + 8 + listH + 14 + 8);
        }
        else
        {
            desired = FallbackHeight(deviceCount);
        }
        if (Native.ConsoleHelper.DebugEnabled)
            Native.ConsoleHelper.WriteDebug($"[popup] measure header={headerH} list={listH} desired={desired} cap={capDip} scroll={desired > capDip}");

        if (desired <= capDip) return (desired, false);
        return (capDip, true);
    }

    /// <summary>重建设备行（托盘刷新回调会带上最新 readings），并按实测内容调整窗口高度。</summary>
    public void Render(IReadOnlyList<BatteryReading> readings, bool force = false)
    {
        if (!force && !AppWindow.IsVisible) return; // 隐藏时跳过整树重建，Show* 路径 force 渲染
        RowsPanel.Children.Clear();
        for (int i = 0; i < readings.Count; i++)
        {
            RowsPanel.Children.Add(BuildRow(readings[i]));
            if (i < readings.Count - 1)
            {
                RowsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = HexBrush("#F1F3F5"),
                    Margin = new Thickness(0, 2, 0, 2),
                });
            }
        }

        // 强制完成布局，拿到真实内容高度
        try { RootGrid.UpdateLayout(); } catch { }

        var (h, scroll) = CalcSizeFromContent(readings.Count);
        RowsScroll.VerticalScrollBarVisibility = scroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        try
        {
            // 内容显式 DIP 尺寸：与窗口物理尺寸 = DIP×scale 严格对齐（避免无边框窗口调整后根布局不撑满露黑底）
            RootGrid.Width = WidthDip;
            RootGrid.Height = h;
            RootGrid.InvalidateMeasure();

            double scale = Scale();
            int physW = (int)Math.Round(WidthDip * scale);
            int physH = (int)Math.Round(h * scale);
            var size = AppWindow.Size;
            if (Math.Abs(size.Height - physH) > 1 || Math.Abs(size.Width - physW) > 1)
                AppWindow.Resize(new SizeInt32(physW, physH));
        }
        catch { }
    }

    private FrameworkElement BuildRow(BatteryReading r)
    {
        var color = HexBrush(r.LevelHex);
        var gray = HexBrush("#9CA3AF");
        var dark = HexBrush("#24292F");

        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) }; // 高度自适应（勿固定，否则测量失真）
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 产品图
        var img = new Image
        {
            Width = 48,
            Height = 48,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 14, 0, 0),
        };
        _ = LoadProductAsync(img, r.Key);
        Grid.SetRow(img, 0); Grid.SetColumn(img, 0); Grid.SetRowSpan(img, 2);
        grid.Children.Add(img);

        // 名称
        var name = new TextBlock
        {
            Text = r.DisplayName,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = dark,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 14, 8, 0),
        };
        Grid.SetRow(name, 0); Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        // 时间（右上）
        var time = new TextBlock
        {
            Text = RelativeTime(r.UpdatedAt),
            FontSize = 11,
            Foreground = gray,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 0, 0),
        };
        Grid.SetRow(time, 0); Grid.SetColumn(time, 2);
        grid.Children.Add(time);

        // 百分比（大绿字）
        var pct = new TextBlock
        {
            Text = r.PercentText,
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = color,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 0),
        };
        Grid.SetRow(pct, 1); Grid.SetColumn(pct, 1);
        grid.Children.Add(pct);

        // 充电中（右侧绿色小字）
        if (r.Charge is ChargeState.Charging or ChargeState.FastCharging)
        {
            var charge = new TextBlock
            {
                Text = r.ChargeText,
                FontSize = 12,
                Foreground = HexBrush("#34C759"),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            Grid.SetRow(charge, 1); Grid.SetColumn(charge, 2);
            grid.Children.Add(charge);
        }

        // 进度条（跨文本两列）：宽度在 Loaded 后按轨道实际宽度计算，100% 时走 Stretch 撑满
        var barHost = new Grid { Height = 8, Margin = new Thickness(0, 12, 0, 0) };
        var track = new Border
        {
            Background = HexBrush("#E9ECEF"),
            CornerRadius = new CornerRadius(4),
            Height = 8,
        };
        var fill = new Border
        {
            Background = color,
            CornerRadius = new CornerRadius(4),
            Height = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
        };
        barHost.Children.Add(track);
        barHost.Children.Add(fill);
        int pctVal = r.Percent ?? 0;
        if (pctVal >= 100)
        {
            // 100%：清掉显式宽度，Stretch 撑满整条轨道（避免 Width 与 Stretch 冲突留灰边）
            fill.ClearValue(FrameworkElement.WidthProperty);
            fill.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        else
        {
            barHost.Loaded += (_, _) =>
            {
                double tw = barHost.ActualWidth;
                if (tw > 0) fill.Width = Math.Max(0, pctVal / 100.0 * tw);
            };
        }
        Grid.SetRow(barHost, 2); Grid.SetColumn(barHost, 1); Grid.SetColumnSpan(barHost, 2);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(barHost);

        return grid;
    }

    private async Task LoadProductAsync(Image img, string key)
    {
        var src = await AssetStore.GetImageAsync(AssetStore.ProductFile(key));
        if (src != null) img.Source = src;
    }

    private static string RelativeTime(DateTimeOffset? at)
    {
        if (at == null) return "—";
        var dt = DateTimeOffset.Now - at.Value;
        if (dt.TotalSeconds < 15) return "刚刚";
        if (dt.TotalMinutes < 60) return $"{(int)dt.TotalMinutes} 分钟前";
        if (dt.TotalHours < 24) return $"{(int)dt.TotalHours} 小时前";
        return at.Value.ToString("HH:mm");
    }

    private static SolidColorBrush HexBrush(string hex)
    {
        byte r = Convert.ToByte(hex.Substring(1, 2), 16);
        byte g = Convert.ToByte(hex.Substring(3, 2), 16);
        byte b = Convert.ToByte(hex.Substring(5, 2), 16);
        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, r, g, b));
    }

    // ---------------- 交互 ----------------

    private void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        Tray.TrayThread.Instance?.RequestRefresh();
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        App.Instance?.ShowMainWindow();
        Hide();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }
}
