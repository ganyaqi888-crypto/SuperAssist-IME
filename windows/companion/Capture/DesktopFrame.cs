using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using DrawingFormat = System.Drawing.Imaging.PixelFormat;
using Screen = System.Windows.Forms.Screen;

namespace SuperAssist;

// Capture first. Even creating a foreground window can dismiss a popup in another app.
// The WPF host declares PerMonitorV2. Only native window placement uses signed screen coordinates.
internal sealed record DesktopFrame(Drawing.Rectangle Bounds, Drawing.Rectangle[] Displays, BitmapSource Pixels)
{
    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern bool BitBlt(nint dst, int x, int y, int width, int height, nint src, int left, int top, uint operation);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    internal static DesktopFrame Freeze()
    {
        var displays = Screen.AllScreens.Select(s => s.Bounds).Distinct().ToArray();
        var bounds = displays.Aggregate(Drawing.Rectangle.Union);
        int w = bounds.Width, h = bounds.Height;
        if (w < 1 || h < 1 || (long)w * h > 64 * 1024 * 1024)
            throw new InvalidOperationException("屏幕范围过大，请调整显示器排列或降低分辨率。");

        nint source = GetDC(0);
        if (source == 0) throw new InvalidOperationException("无法读取当前桌面。");
        try { return new(bounds, displays, CopyFromDc(source, bounds)); }
        finally { ReleaseDC(0, source); }
    }

    internal static BitmapSource CopyFromDc(nint source, Drawing.Rectangle bounds)
    {
        int w = bounds.Width, h = bounds.Height;
        using var bitmap = new Drawing.Bitmap(w, h, DrawingFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.Black);
            nint target = graphics.GetHdc();
            try
            {
                const uint copy = 0x00CC0020, layered = 0x40000000;
                if (!BitBlt(target, 0, 0, w, h, source, bounds.Left, bounds.Top, copy | layered))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { graphics.ReleaseHdc(target); }
        }

        return CopyPixels(bitmap);
    }

    static BitmapSource CopyPixels(Drawing.Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        var data = bitmap.LockBits(new Drawing.Rectangle(0, 0, w, h),
            Drawing.Imaging.ImageLockMode.ReadOnly, DrawingFormat.Format32bppRgb);
        try
        {
            var pixels = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null,
                data.Scan0, checked(data.Stride * h), data.Stride);
            pixels.Freeze();
            return pixels;
        }
        finally { bitmap.UnlockBits(data); }
    }

    internal Rect Area(Drawing.Rectangle display) =>
        new(display.Left - Bounds.Left, display.Top - Bounds.Top, display.Width, display.Height);

    internal Point Snap(Point p)
    {
        foreach (var display in Displays)
        {
            var area = Area(display);
            if (p.X >= area.Left && p.X < area.Right && p.Y >= area.Top && p.Y < area.Bottom)
                return CaptureDocument.SnapEdge(p, area);
        }
        return p;
    }

    internal static void Place(Window window, Drawing.Rectangle bounds)
    {
        const uint noActivate = 0x10, noZOrder = 0x04;
        if (!SetWindowPos(new WindowInteropHelper(window).Handle, 0, bounds.Left, bounds.Top,
                          bounds.Width, bounds.Height, noActivate | noZOrder))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
