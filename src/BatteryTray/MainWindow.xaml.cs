using BatteryTray.Assets;
using BatteryTray.Core;
using BatteryTray.Tray;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BatteryTray;

public sealed partial class MainWindow : Window
{
    private bool _allowClose;
    private bool _suppressEvents;
    private readonly List<FrameworkElement> _cards = new();
    private IReadOnlyList<BatteryReading> _lastReadings = Array.Empty<BatteryReading>();

    public MainWindow()
    {
        InitializeComponent();
        Title = "无线外设电量";

        Closed += MainWindow_Closed;

        try
        {
            // AppWindow.Resize 使用物理像素：DIP 尺寸 × DPI 缩放
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            double scale = Native.User32Native.GetDpiForWindow(hwnd) / 96.0;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                (int)Math.Round(1180 * scale), (int)Math.Round(700 * scale)));
        }
        catch { }

        BuildIntervalOptions();
        SyncSettingsToUi();
        try
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(LoadingPanel, "LoadingPanel");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LoadingPanel, "LoadingPanel");
        }
        catch { }
        _ = LoadAppIconAsync();
        Render(BatteryService.Last);
    }

    private async Task LoadAppIconAsync()
    {
        var img = await AssetStore.GetImageAsync("app-icon.png");
        if (img != null) AppIconImage.Source = img;
    }

    private void MainWindow_Closed(object? sender, WindowEventArgs args)
    {
        if (!_allowClose)
        {
            args.Handled = true;
            try { AppWindow.Hide(); } catch { }
        }
    }

    public void AllowCloseOnExit() => _allowClose = true;

    public void ActivateAndForeground()
    {
        try { AppWindow.Show(); } catch { }
        Render(BatteryService.Last); // 显示时立即用最新数据渲染（隐藏期间跳过了重建）
        Activate();
        Native.WindowHelper.BringToFront(this);
    }

    // ---------------- 渲染（还原主界面.png） ----------------

    public void Render(IReadOnlyList<BatteryReading> readings)
    {
        if (!AppWindow.IsVisible) return; // 隐藏时跳过整树重建，显示路径会补渲染
        // 有结果 → 卡片；无结果（首读）→ loading
        bool has = readings.Count > 0;
        LoadingPanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        CardsScroll.Visibility = has ? Visibility.Visible : Visibility.Collapsed;

        _lastReadings = readings;
        _cards.Clear();
        foreach (var r in readings)
            _cards.Add(BuildCard(r));
        LayoutCards();

        int ok = readings.Count(r => r.Success);
        var last = readings.Where(r => r.UpdatedAt != null).OrderByDescending(r => r.UpdatedAt).FirstOrDefault();
        StatusText.Text = last != null
            ? $"{ok}/{readings.Count} 台已读到 · {last.UpdatedAt:HH:mm:ss}"
            : $"{ok}/{readings.Count} 台已读到";
    }

    /// <summary>自适应布局（类 flex-wrap）：按可用宽度计算列数，卡片等宽换行，超高走滚动条。</summary>
    private void LayoutCards()
    {
        CardsGrid.Children.Clear();
        CardsGrid.ColumnDefinitions.Clear();
        CardsGrid.RowDefinitions.Clear();
        if (_cards.Count == 0) return;

        const double gap = 16;
        const double minCardW = 340;
        const double cardH = 400;

        double avail = Math.Max(minCardW, CardsScroll.ViewportWidth - 4);
        int cols = Math.Max(1, (int)Math.Floor((avail + gap) / (minCardW + gap)));
        double cardW = (avail - gap * (cols - 1)) / cols;
        int rows = (int)Math.Ceiling(_cards.Count / (double)cols);

        for (int c = 0; c < cols; c++)
            CardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cardW) });
        for (int r = 0; r < rows; r++)
            CardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cardH) });

        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            card.Width = cardW;
            card.Height = cardH;
            int row = i / cols, col = i % cols;
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            // 外边距用列/行间距模拟
            card.Margin = new Thickness(
                col == 0 ? 0 : gap / 2,
                row == 0 ? 0 : gap / 2,
                col == cols - 1 ? 0 : gap / 2,
                row == rows - 1 ? 0 : gap / 2);
            CardsGrid.Children.Add(card);
        }
    }

    private void CardsScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutCards();
    }

    private FrameworkElement BuildCard(BatteryReading r)
    {
        var levelBrush = HexBrush(r.LevelHex);

        var card = new Border
        {
            Width = 470,
            Height = 400,
            Background = HexBrush("#FFFFFF"),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(20),
        };
        try
        {
            card.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
            card.Translation = new System.Numerics.Vector3(0, 3, 0);
        }
        catch { }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 顶：百分比区
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 产品图
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 名称+标签
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 来源行

        // —— 顶行（右对齐：百分比 + ⚡ + 电池字形）——
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var pct = new TextBlock
        {
            Text = r.PercentText,
            FontSize = 30,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = levelBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        top.Children.Add(pct);

        if (r.Charge is ChargeState.Charging or ChargeState.FastCharging)
        {
            var bolt = new FontIcon
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Glyph = "", // LightningBolt (Segoe MDL2 E945)
                FontSize = 18,
                Foreground = HexBrush("#34C759"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            top.Children.Add(bolt);
        }

        top.Children.Add(CreateBatteryGlyph(r.Percent, r.Charge));
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        // —— 产品图 ——
        var img = new Image
        {
            Stretch = Stretch.Uniform,
            MaxHeight = 240,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _ = LoadProductAsync(img, r.Key);
        Grid.SetRow(img, 1);
        grid.Children.Add(img);

        // —— 名称 + 类型标签 ——
        var nameRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        var name = new TextBlock
        {
            Text = r.DisplayName,
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = HexBrush("#1F2328"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        nameRow.Children.Add(name);

        var tag = new Border
        {
            Background = HexBrush("#EDEFF2"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tag.Child = new TextBlock
        {
            Text = r.Key switch { "mouse" => "鼠标", "keyboard" => "键盘", _ => "耳机" },
            FontSize = 12,
            Foreground = HexBrush("#6B7280"),
        };
        nameRow.Children.Add(tag);
        Grid.SetRow(nameRow, 2);
        grid.Children.Add(nameRow);

        // —— 来源 · 放电中/充电中 ——
        string state = r.Charge switch
        {
            ChargeState.Normal => "放电中",
            ChargeState.Charging => "充电中",
            ChargeState.FastCharging => "快充",
            _ => "",
        };
        string source = state.Length > 0 ? $"{r.Source} · {state}" : r.Source;
        var src = new TextBlock
        {
            Text = r.Success ? source : (r.Hint ?? r.Source),
            FontSize = 12,
            Foreground = HexBrush("#8B949E"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(src, 3);
        grid.Children.Add(src);

        card.Child = grid;
        return card;
    }

    /// <summary>电池字形：描边外框 + 左填充 + 右凸点（按电量宽度）。</summary>
    private FrameworkElement CreateBatteryGlyph(int? percent, ChargeState charge)
    {
        var color = HexBrush(LevelColorHex(percent));
        // 内腔宽 = 30-2*2 边框 = 26；左右各留 3px 内边距 → 填充最大 20（修复100%时溢出外框）
        double fillMax = 20;
        double fillW = percent.HasValue ? Math.Clamp(percent.Value, 0, 100) / 100.0 * fillMax : 0;

        var host = new Grid { Width = 34, Height = 16, VerticalAlignment = VerticalAlignment.Center };

        var body = new Border
        {
            Width = 30,
            Height = 15,
            BorderBrush = color,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fill = new Border
        {
            Background = color,
            CornerRadius = new CornerRadius(2),
            Height = 7,
            Width = Math.Max(2, fillW),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
        };

        var bodyGrid = new Grid();
        bodyGrid.Children.Add(fill);
        body.Child = bodyGrid;

        var nub = new Border
        {
            Width = 3,
            Height = 7,
            Background = color,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(30, 0, 0, 0),
        };

        host.Children.Add(body);
        host.Children.Add(nub);
        return host;
    }

    private static string LevelColorHex(int? p) => p switch
    {
        null => "#C7CCD4",
        >= 60 => "#2FA84F",
        >= 30 => "#E8A13A",
        _ => "#DC4A3F",
    };

    private async Task LoadProductAsync(Image img, string key)
    {
        var src = await AssetStore.GetImageAsync(AssetStore.ProductFile(key));
        if (src != null) img.Source = src;
    }

    private static SolidColorBrush HexBrush(string hex)
    {
        byte r = Convert.ToByte(hex.Substring(1, 2), 16);
        byte g = Convert.ToByte(hex.Substring(3, 2), 16);
        byte b = Convert.ToByte(hex.Substring(5, 2), 16);
        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, r, g, b));
    }

    // ---------------- 设置控件 ----------------

    private void BuildIntervalOptions()
    {
        if (IntervalCombo.Items.Count > 0) return;
        (string label, int sec)[] options =
        {
            ("30 秒", 30), ("1 分钟", 60), ("2 分钟", 120), ("5 分钟", 300),
            ("10 分钟", 600), ("20 分钟", 1200), ("30 分钟", 1800),
        };
        foreach (var (label, sec) in options)
            IntervalCombo.Items.Add(new ComboBoxItem { Content = label, Tag = sec });
    }

    private void SyncSettingsToUi()
    {
        var s = SettingsStore.Load();
        for (int i = 0; i < IntervalCombo.Items.Count; i++)
        {
            if (IntervalCombo.Items[i] is ComboBoxItem it && it.Tag is int sec && sec == s.IntervalSeconds)
            {
                _suppressEvents = true;
                IntervalCombo.SelectedIndex = i;
                _suppressEvents = false;
                break;
            }
        }
        _suppressEvents = true;
        AutostartCheck.IsChecked = Shell.AutostartManager.IsEnabled();
        LowPctBox.Text = s.LowBatteryPercent.ToString();
        LowHoursBox.Text = s.LowBatteryIntervalHours.ToString("0.##",
            System.Globalization.CultureInfo.InvariantCulture);
        _suppressEvents = false;
    }

    private void IntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (IntervalCombo.SelectedItem is not ComboBoxItem { Tag: int sec }) return;
        SettingsStore.Update(s =>
        {
            if (s.IntervalSeconds == sec) return false;
            s.IntervalSeconds = sec;
            return true;
        });
        TrayThread.Instance?.SetInterval(sec * 1000);
    }

    private void AutostartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool on = AutostartCheck.IsChecked == true;
        try
        {
            Shell.AutostartManager.SetEnabled(on);
        }
        catch
        {
            _suppressEvents = true;
            AutostartCheck.IsChecked = Shell.AutostartManager.IsEnabled();
            _suppressEvents = false;
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        ShowLoading("正在刷新…");
        TrayThread.Instance?.RequestRefresh();
    }

    /// <summary>重新读取设备：清设备缓存 + 强制重建推送监听通道 + 全量重枚举后刷新（带 loading）。</summary>
    private void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        ShowLoading("正在重新扫描设备…");
        BatteryService.Rescan();
        TrayThread.Instance?.RequestRefresh();
    }

    /// <summary>手动读取中的 loading：收起旧卡片、转圈等待新结果。</summary>
    private void ShowLoading(string status)
    {
        LoadingPanel.Visibility = Visibility.Visible;
        CardsScroll.Visibility = Visibility.Collapsed;
        StatusText.Text = status;
    }

    private void DebugButton_Click(object sender, RoutedEventArgs e)
        => App.Instance?.EnsureDebugWindow();

    private void ExitButton_Click(object sender, RoutedEventArgs e)
        => App.Instance?.RequestExit();

    private void LowBatterySettings_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        SettingsStore.Update(s =>
        {
            bool dirty = false;
            if (int.TryParse(LowPctBox.Text?.Trim(), out int pct) && pct >= 1 && pct <= 100 && s.LowBatteryPercent != pct)
            {
                s.LowBatteryPercent = pct;
                dirty = true;
            }
            if (double.TryParse(LowHoursBox.Text?.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double hrs) && hrs >= 0 && hrs <= 24 * 30
                    && Math.Abs(s.LowBatteryIntervalHours - hrs) > 0.001)
            {
                s.LowBatteryIntervalHours = hrs;
                dirty = true;
            }
            return dirty;
        });
    }

    /// <summary>低电量通知测试：立即发一条系统通知（演示文案，不写提醒时间戳、不受阈值限制）。</summary>
    private void TestToast_Click(object sender, RoutedEventArgs e)
    {
        var readings = BatteryService.Last;
        var src = readings.FirstOrDefault(r => r.Key == "mouse") ?? readings.FirstOrDefault();
        string name = src?.DisplayName ?? "达尔优 EM901 鼠标";
        Tray.TrayThread.Instance?.ShowSystemNotification("低电量提醒", $"{name} 电量仅剩 12%", src?.Key ?? "mouse");
    }
}
