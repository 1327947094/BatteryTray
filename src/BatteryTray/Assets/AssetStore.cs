using System.Reflection;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BatteryTray.Assets;

/// <summary>
/// 嵌入资源图片存取：
/// - 托盘字形（icon-*）：一次性解码为 BGRA 缓存（托盘线程同步绘制使用）
/// - UI 图片（product-*/app-icon）：BitmapImage 缓存供 Image 控件使用
/// </summary>
public static class AssetStore
{
    private const string Prefix = "BatteryTray.Assets.";

    public sealed record Glyph(int Width, int Height, byte[] Bgra);

    private static readonly Dictionary<string, Glyph> GlyphCache = new();
    private static readonly Dictionary<string, BitmapImage> ImageCache = new();
    private static readonly object Gate = new();

    public static byte[] GetBytes(string fileName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(Prefix + fileName)
            ?? throw new FileNotFoundException($"资源缺失: {Prefix}{fileName}");
        var buf = new byte[s.Length];
        s.ReadExactly(buf);
        return buf;
    }

    /// <summary>预解码托盘字形（应在 UI 线程调用一次）。</summary>
    public static async Task PreloadGlyphsAsync()
    {
        foreach (var f in new[] { "icon-mouse.png", "icon-keyboard.png", "icon-headset.png" })
            await LoadGlyphAsync(f);
    }

    public static async Task<Glyph?> GetGlyphAsync(string fileName)
    {
        lock (Gate)
        {
            if (GlyphCache.TryGetValue(fileName, out var g)) return g;
        }
        return await LoadGlyphAsync(fileName);
    }

    /// <summary>同步取已缓存字形（托盘绘制路径；未就绪返回 null）。</summary>
    public static Glyph? TryGetGlyph(string fileName)
    {
        lock (Gate)
        {
            GlyphCache.TryGetValue(fileName, out var g);
            return g;
        }
    }

    private static async Task<Glyph?> LoadGlyphAsync(string fileName)
    {
        lock (Gate)
        {
            if (GlyphCache.TryGetValue(fileName, out var g)) return g;
        }
        try
        {
            var bytes = GetBytes(fileName);
            using var ras = new InMemoryRandomAccessStream();
            var writer = new DataWriter(ras);
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
            ras.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ras);
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var glyph = new Glyph((int)decoder.PixelWidth, (int)decoder.PixelHeight, pixelData.DetachPixelData());
            lock (Gate)
            {
                GlyphCache[fileName] = glyph;
            }
            return glyph;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<BitmapImage?> GetImageAsync(string fileName)
    {
        lock (Gate)
        {
            if (ImageCache.TryGetValue(fileName, out var img)) return img;
        }
        try
        {
            var bytes = GetBytes(fileName);
            using var ras = new InMemoryRandomAccessStream();
            var writer = new DataWriter(ras);
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
            ras.Seek(0);
            var bmp = new BitmapImage();
            bmp.SetSource(ras);
            lock (Gate)
            {
                ImageCache[fileName] = bmp;
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // —— 设备键 → 文件名映射 ——
    public static string GlyphFile(string deviceKey) => deviceKey switch
    {
        "mouse" => "icon-mouse.png",
        "keyboard" => "icon-keyboard.png",
        _ => "icon-headset.png",
    };

    public static string ProductFile(string deviceKey) => deviceKey switch
    {
        "mouse" => "product-mouse.png",
        "keyboard" => "product-keyboard.png",
        _ => "product-headset.png",
    };
}
