using System.Runtime.InteropServices;
using BatteryTray.Assets;
using BatteryTray.Core;

namespace BatteryTray.Tray;

/// <summary>
/// 托盘图标软件渲染器：
/// 白色圆底 + 居中设备字形 + 下半圆弧形进度条（左0%→经底部→右100%，电量分级配色）
/// + 充电时在进度条中间（正下方内侧）画绿色小闪电。
/// 直接对 BGRA 缓冲做带覆盖率抗锯齿的合成，最后 CreateIconIndirect。
/// </summary>
public static class TrayArt
{
    private const uint ClrTrack = 0xD8DDE4;   // 进度条底槽 浅灰（白底上更清晰）
    private const uint ClrGreen = 0x34C759;   // 充电闪电/绿色
    private const uint ClrBorder = 0xD8DCE3;  // 圆底描边

    /// <summary>电量分级色（≥60绿 / 30–59黄 / &lt;30红），uint=0xRRGGBB。</summary>
    public static uint LevelColor(int? percent) => percent switch
    {
        null => 0xC7CCD4,
        >= 60 => 0x2FA84F,
        >= 30 => 0xE8A13A,
        _ => 0xDC4A3F,
    };

    public static IntPtr DrawDeviceIcon(int? percent, ChargeState charge, AssetStore.Glyph? glyph, int px)
    {
        uint[] pixels = RenderPixels(percent, charge, glyph, px);
        var bmp = new PixelBuf(px);
        Array.Copy(pixels, bmp.Px, pixels.Length);
        return CreateIcon(bmp, px);
    }

    /// <summary>渲染像素（ARGB，straight alpha）——预览与绘制共用。</summary>
    public static uint[] RenderPixels(int? percent, ChargeState charge, AssetStore.Glyph? glyph, int px)
    {
        px = Math.Max(32, px);
        var bmp = new PixelBuf(px);

        float cx = (px - 1) / 2f, cy = (px - 1) / 2f;
        float r = px / 2f - 0.5f;          // 外圆半径
        float rIn = r - 3.2f;              // 进度弧中心线（再加粗）
        float halfBand = 3.0f;             // 弧带半宽（更粗）
        float aa = 0.9f;

        uint levelColor = LevelColor(percent);
        float valueT = percent.HasValue ? Math.Clamp(percent.Value, 0, 100) / 100f : 0f;

        // —— 1) 白色圆底 + 描边（覆盖率抗锯齿）——
        for (int y = 0; y < px; y++)
        {
            for (int x = 0; x < px; x++)
            {
                float dx = x - cx, dy = y - cy;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                float covEdge = Clamp((r + aa - d) / (2 * aa));          // 外缘
                if (covEdge <= 0f) continue;
                float covIn = Clamp((r - 1.2f + aa - d) / (2 * aa));     // 描边内圈(1.2px)
                // 底色白，靠近边缘渐入描边色
                uint col = LerpColor(0xFFFFFF, ClrBorder, 1f - Clamp(covIn / Math.Max(covEdge, 0.01f)));
                Blend(ref bmp[y * px + x], col, covEdge);
            }
        }

        // —— 2) 下半圆进度带（track + value）——
        if (percent.HasValue || true) // 无读数也画底槽
        {
            for (int y = (int)cy; y < px; y++) // 下半（含直径线）
            {
                for (int x = 0; x < px; x++)
                {
                    float dx = x - cx, dy = y - cy;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    float dev = MathF.Abs(d - rIn);
                    float cov = Clamp((halfBand + aa - dev) / (2 * aa));
                    if (cov <= 0f) continue;
                    // 角度参数：西180°→南90°→东0°，t=(180-angle)/180
                    float angle = MathF.Atan2(dy, dx) * 180f / MathF.PI; // 0..180（下半）
                    float t = (180f - angle) / 180f;
                    uint col = ClrTrack;
                    if (percent.HasValue && t <= valueT) col = levelColor;
                    Blend(ref bmp[y * px + x], col, cov);
                }
            }
        }

        // —— 3) 居中设备字形（更大：占圆内更多面积）——
        if (glyph != null)
        {
            float side = r * 1.12f;
            float gcx = cx, gcy = cy - r * 0.14f;
            BlitGlyph(bmp, glyph, gcx - side / 2f, gcy - side / 2f, side);
        }

        // —— 4) 充电：进度条中间（正下方内侧）的绿色小闪电 ——
        if (charge is ChargeState.Charging or ChargeState.FastCharging)
        {
            float lw = r * 0.42f, lh = r * 0.28f;
            float lx = cx - lw / 2f, ly = cy + r * 0.60f - lh / 2f;
            DrawLightning(bmp, lx, ly, lw, lh, ClrGreen);
        }

        return bmp.Px;
    }

    // ---------------- 像素工具 ----------------

    private sealed class PixelBuf
    {
        public readonly int W;
        public readonly uint[] Px; // 0xAARRGGBB
        public PixelBuf(int w) { W = w; Px = new uint[w * w]; }
        public ref uint this[int i] => ref Px[i];
    }

    private static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    private static uint LerpColor(uint a, uint b, float t)
    {
        if (t <= 0) return a;
        if (t >= 1) return b;
        int ar = (int)((a >> 16) & 0xFF), ag = (int)((a >> 8) & 0xFF), ab = (int)(a & 0xFF);
        int br = (int)((b >> 16) & 0xFF), bg = (int)((b >> 8) & 0xFF), bb = (int)(b & 0xFF);
        uint r = (uint)(ar + (br - ar) * t);
        uint g = (uint)(ag + (bg - ag) * t);
        uint bl = (uint)(ab + (bb - ab) * t);
        return (r << 16) | (g << 8) | bl;
    }

    /// <summary>src over dst（straight alpha），coverage=src 不透明度0..1。</summary>
    private static void Blend(ref uint dst, uint srcRgb, float coverage)
    {
        if (coverage <= 0f) return;
        int dstA = (int)((dst >> 24) & 0xFF);
        float sa = coverage;
        float da = dstA / 255f;
        float outA = sa + da * (1f - sa);
        if (outA <= 0f) { dst = 0; return; }
        int sr = (int)((srcRgb >> 16) & 0xFF), sg = (int)((srcRgb >> 8) & 0xFF), sb = (int)(srcRgb & 0xFF);
        int dr = (int)((dst >> 16) & 0xFF), dg = (int)((dst >> 8) & 0xFF), db = (int)(dst & 0xFF);
        int or_ = (int)((sr * sa + dr * da * (1f - sa)) / outA);
        int og = (int)((sg * sa + dg * da * (1f - sa)) / outA);
        int ob = (int)((sb * sa + db * da * (1f - sa)) / outA);
        int oa = (int)Math.Clamp(outA * 255f, 0f, 255f);
        dst = ((uint)oa << 24) | ((uint)or_ << 16) | ((uint)og << 8) | (uint)ob;
    }

    private static void BlitGlyph(PixelBuf buf, AssetStore.Glyph glyph, float dstX, float dstY, float dstSide)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(dstX));
        int y0 = Math.Max(0, (int)MathF.Floor(dstY));
        int x1 = Math.Min(buf.W, (int)MathF.Ceiling(dstX + dstSide));
        int y1 = Math.Min(buf.W, (int)MathF.Ceiling(dstY + dstSide));
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                float u = (x + 0.5f - dstX) / dstSide;
                float v = (y + 0.5f - dstY) / dstSide;
                if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;
                int sx = Math.Min(glyph.Width - 1, (int)(u * glyph.Width));
                int sy = Math.Min(glyph.Height - 1, (int)(v * glyph.Height));
                int si = (sy * glyph.Width + sx) * 4;
                byte b = glyph.Bgra[si], g = glyph.Bgra[si + 1], r = glyph.Bgra[si + 2], a = glyph.Bgra[si + 3];
                if (a == 0) continue;
                uint rgb = ((uint)r << 16) | ((uint)g << 8) | b;
                Blend(ref buf[y * buf.W + x], rgb, a / 255f);
            }
        }
    }

    private static void DrawLightning(PixelBuf buf, float x, float y, float w, float h, uint color)
    {
        // 6 点闪电多边形（单位坐标）
        float[] ux = { 0.66f, 0.10f, 0.44f, 0.28f, 0.90f, 0.56f };
        float[] uy = { 0.00f, 0.58f, 0.58f, 1.00f, 0.40f, 0.40f };
        int n = ux.Length;
        var ptsX = new float[n];
        var ptsY = new float[n];
        for (int i = 0; i < n; i++)
        {
            ptsX[i] = x + ux[i] * w;
            ptsY[i] = y + uy[i] * h;
        }
        int minX = Math.Max(0, (int)MathF.Floor(x));
        int minY = Math.Max(0, (int)MathF.Floor(y));
        int maxX = Math.Min(buf.W - 1, (int)MathF.Ceiling(x + w));
        int maxY = Math.Min(buf.W - 1, (int)MathF.Ceiling(y + h));
        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                if (!PointInPoly(px + 0.5f, py + 0.5f, ptsX, ptsY)) continue;
                Blend(ref buf[py * buf.W + px], color, 1f);
            }
        }
    }

    private static bool PointInPoly(float x, float y, float[] ptsX, float[] ptsY)
    {
        bool inside = false;
        for (int i = 0, j = ptsX.Length - 1; i < ptsX.Length; j = i++)
        {
            float xi = ptsX[i], yi = ptsY[i], xj = ptsX[j], yj = ptsY[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }

    // ---------------- GDI 建图标 ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER h;
        public uint c0, c1, c2, c3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, IntPtr bits);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO ii);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    private static IntPtr CreateIcon(PixelBuf buf, int px)
    {
        IntPtr hdcScreen = GetDC(IntPtr.Zero);
        IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
        IntPtr dib = IntPtr.Zero, mask = IntPtr.Zero, icon = IntPtr.Zero;
        try
        {
            var bmi = new BITMAPINFO();
            bmi.h.biSize = Marshal.SizeOf<BITMAPINFOHEADER>();
            bmi.h.biWidth = px;
            bmi.h.biHeight = -px;
            bmi.h.biPlanes = 1;
            bmi.h.biBitCount = 32;
            bmi.h.biCompression = BI_RGB;
            dib = CreateDIBSection(hdcScreen, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) return IntPtr.Zero;

            unsafe
            {
                var dst = (uint*)bits;
                for (int i = 0; i < px * px; i++) dst[i] = buf.Px[i];
            }

            int stride = ((px + 31) / 32) * 4;
            var maskBits = new byte[stride * px];
            unsafe
            {
                fixed (byte* mp = maskBits)
                {
                    mask = CreateBitmap(px, px, 1, 1, (IntPtr)mp);
                }
            }
            if (mask == IntPtr.Zero) return IntPtr.Zero;

            var ii = new ICONINFO { fIcon = true, hbmMask = mask, hbmColor = dib };
            icon = CreateIconIndirect(ref ii);
            return icon;
        }
        finally
        {
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (mask != IntPtr.Zero) DeleteObject(mask);
        }
    }

    private const int BI_RGB = 0;

    public static void Destroy(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}
