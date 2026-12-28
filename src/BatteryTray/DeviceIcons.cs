using Path = Microsoft.UI.Xaml.Shapes.Path;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace BatteryTray;

/// <summary>设备线性图标（鼠标 / 键盘 / 耳机），与卡片深色主题一致。</summary>
public static class DeviceIcons
{
    // 与 SVG 同源：24×24 viewBox，1.5 描边
    private const string MouseData =
        "M12 2.5C9.24 2.5 6.75 4.74 6.75 7.5v9C6.75 19.26 9.24 21.5 12 21.5s5.25-2.24 5.25-5v-9c0-2.76-2.24-5-5.24-5z " +
        "M12 7v3.5";

    private const string KeyboardData =
        "M4.5 6.5h15A2.5 2.5 0 0 1 22 9v6a2.5 2.5 0 0 1-2.5 2.5h-15A2.5 2.5 0 0 1 2 15V9a2.5 2.5 0 0 1 2.5-2.5z " +
        "M6 10h0.01M9.25 10h0.01M12.5 10h0.01M15.75 10h0.01M19 10h0.01 " +
        "M8 14h8";

    private const string HeadsetData =
        "M4.5 14v-2a7.5 7.5 0 0 1 15 0v2 " +
        "M6.5 13.5h-2A1.5 1.5 0 0 0 3 15v3.5A1.5 1.5 0 0 0 4.5 20h2A1.5 1.5 0 0 0 8 18.5V15A1.5 1.5 0 0 0 6.5 13.5z " +
        "M17.5 13.5h2A1.5 1.5 0 0 1 21 15v3.5a1.5 1.5 0 0 1-1.5 1.5h-2A1.5 1.5 0 0 1 16 18.5V15a1.5 1.5 0 0 1 1.5-1.5z " +
        "M6.5 18.5v1a2 2 0 0 0 2 2H10";

    private static readonly Brush StrokeBrush =
        new SolidColorBrush(ColorHelper.FromArgb(255, 0xC9, 0xD1, 0xE0));

    /// <summary>按设备 Key（mouse / keyboard / headset）创建图标；未知 Key 返回空 Path。
    /// WinUI 无 Geometry.Parse，改用 XamlReader 在 XAML 机制内解析 Data 字符串。</summary>
    public static Path Create(string? key, double size = 28)
    {
        string data = key switch
        {
            "keyboard" => KeyboardData,
            "headset" => HeadsetData,
            "mouse" => MouseData,
            _ => "M0 0",
        };

        string w = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string xaml =
            "<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "Data=\"" + data + "\" " +
            "Stroke=\"#C9D1E0\" StrokeThickness=\"1.5\" " +
            "StrokeStartLineCap=\"Round\" StrokeEndLineCap=\"Round\" StrokeLineJoin=\"Round\" " +
            "Stretch=\"Uniform\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" " +
            "Width=\"" + w + "\" Height=\"" + w + "\" Margin=\"0,0,10,0\" />";
        return (Path)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
    }
}
