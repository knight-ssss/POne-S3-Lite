using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class GlassShadow : NativeWindow, IDisposable
{
    const int Popup = unchecked((int)0x80000000);
    const int Layered = 0x80000, NoActivate = 0x08000000, ToolWindow = 0x80, Transparent = 0x20;
    const uint PlaceOnly = 0x0013, NoZOrder = 0x0004, NoOwnerZOrder = 0x0200, Show = 0x0040, UseAlpha = 2;

    readonly int margin;
    readonly Size size;
    IntPtr memoryDc, bitmap, previousBitmap;
    bool shown;
    byte lastAlpha;
    Point lastLocation;

    public static GlassShadow Create(IntPtr owner, Size surface, int radius, double minimumScale = 0, Color? color = null)
    {
        try { return new GlassShadow(owner, surface, radius, minimumScale, color ?? Color.FromArgb(61, 75, 98)); }
        catch (ExternalException) { return null; }
    }

    GlassShadow(IntPtr owner, Size surface, int radius, double minimumScale, Color color)
    {
        double scale = Math.Max(minimumScale, surface.Width / 544.0);
        margin = (int)Math.Ceiling(82 * scale);
        size = new Size(surface.Width + 2 * margin, surface.Height + 2 * margin);
        try
        {
            memoryDc = CreateCompatibleDC(IntPtr.Zero);
            if (memoryDc == IntPtr.Zero) throw new Win32Exception();
            var info = new BitmapInfo { HeaderSize = 40, Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 };
            IntPtr pixels;
            bitmap = CreateDIBSection(memoryDc, ref info, 0, out pixels, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || pixels == IntPtr.Zero) throw new Win32Exception();
            Render(pixels, surface, radius, scale, color);
            var previous = SelectObject(memoryDc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception();
            previousBitmap = previous;
            // 可穿透点击的附属阴影环随窗口表面移动，并跟随激活与模态层级变化。
            CreateHandle(new CreateParams { Parent = owner, Style = Popup, ExStyle = Layered | NoActivate | ToolWindow | Transparent });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void Render(IntPtr pixels, Size surface, int radius, double scale, Color color)
    {
        var row = new int[size.Width];
        double centerX = margin + surface.Width / 2.0, centerY = margin + surface.Height / 2.0;
        double coreX = surface.Width / 2.0 - radius, coreY = surface.Height / 2.0 - radius;
        double ambientWidth = 13 * scale, lowerWidth = 23 * scale, lowerOffset = 14 * scale;
        int side = Math.Min(size.Width / 2, margin + radius);
        double previousAmbient = -1, previousLower = -1;
        for (int y = 0; y < size.Height; y++)
        {
            double ambientY = Math.Max(0, Math.Abs(y + 0.5 - centerY) - coreY);
            double lowerY = Math.Max(0, Math.Abs(y + 0.5 - centerY - lowerOffset) - coreY);
            if (ambientY != previousAmbient || lowerY != previousLower)
            {
                for (int x = 0; x < side; x++)
                {
                    double dx = Math.Max(0, centerX - x - 0.5 - coreX);
                    row[x] = row[size.Width - 1 - x] = ShadowPixel(dx, ambientY, lowerY, radius, ambientWidth, lowerWidth, color);
                }
                int middle = ShadowPixel(0, ambientY, lowerY, radius, ambientWidth, lowerWidth, color);
                for (int x = side; x < size.Width - side; x++) row[x] = middle;
                previousAmbient = ambientY;
                previousLower = lowerY;
            }
            Marshal.Copy(row, 0, IntPtr.Add(pixels, y * size.Width * 4), row.Length);
        }
    }

    static int ShadowPixel(double x, double y, double lowerY, int radius, double ambientWidth, double lowerWidth, Color color)
    {
        double squared = x * x + y * y;
        if (squared <= radius * radius) return 0;
        double ambient = (Math.Sqrt(squared) - radius) / ambientWidth;
        double lower = Math.Max(0, Math.Sqrt(x * x + lowerY * lowerY) - radius) / lowerWidth;
        int alpha = (int)Math.Round(255 * (1 - (1 - 0.07 * Math.Exp(-0.5 * ambient * ambient)) *
            (1 - 0.125 * Math.Exp(-0.5 * lower * lower))));
        return alpha << 24 | (color.R * alpha / 255) << 16 | (color.G * alpha / 255) << 8 | color.B * alpha / 255;
    }

    public void ShowAt(Point location, double opacity)
    {
        if (opacity <= 0) { Hide(); return; }
        byte alpha = (byte)Math.Round(opacity * 255);
        var destination = new Point(location.X - margin, location.Y - margin);
        if (!shown || alpha != lastAlpha || destination != lastLocation)
        {
            Point source = Point.Empty;
            Size extent = size;
            var blend = new BlendFunction { Opacity = alpha, AlphaFormat = 1 };
            if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref destination, ref extent, memoryDc, ref source, 0, ref blend, UseAlpha))
            {
                Hide();
                return;
            }
            lastAlpha = alpha;
            lastLocation = destination;
        }
        if (!shown) shown = SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, PlaceOnly | NoZOrder | NoOwnerZOrder | Show);
    }

    public void Hide()
    {
        if (shown) ShowWindow(Handle, 0);
        shown = false;
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
        if (previousBitmap != IntPtr.Zero) SelectObject(memoryDc, previousBitmap);
        if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
        previousBitmap = bitmap = memoryDc = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BlendFunction { public byte Operation, Flags, Opacity, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public uint HeaderSize;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int PixelsPerMeterX, PixelsPerMeterY;
        public uint ColorsUsed, ImportantColors;
    }

    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr window, IntPtr display, ref Point destination, ref Size extent,
        IntPtr sourceDc, ref Point source, uint key, ref BlendFunction blend, uint flags);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage,
        out IntPtr pixels, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);
}
