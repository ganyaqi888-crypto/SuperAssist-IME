using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace SuperAssist;

// One borderless HWND per display. No single WPF DIP scale is correct across a mixed-DPI desktop.
internal sealed class CaptureOverlay : Window
{
    readonly Canvas floating = new();
    readonly CaptureSurface surface;
    internal Rect Area { get; }
    internal double Scale => ActualWidth > 0 ? Area.Width / ActualWidth : 1;

    internal CaptureOverlay(CaptureSession session, DesktopFrame frame, Drawing.Rectangle display)
    {
        Area = frame.Area(display);
        Title = "截图与标注";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Black;
        var tile = new CroppedBitmap(frame.Pixels, CaptureDocument.Pixels(Area));
        tile.Freeze();
        var screen = new Image { Source = tile, Stretch = Stretch.Fill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(screen, BitmapScalingMode.NearestNeighbor);
        surface = new CaptureSurface(session, Area);
        Content = new Grid { ClipToBounds = true, Children = { screen, surface, floating } };
        SourceInitialized += (_, _) =>
        {
            DesktopFrame.Place(this, display);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook((nint hwnd, int message, nint w, nint l, ref bool handled) =>
            {
                if (message == 0x007E) Dispatcher.InvokeAsync(session.Close); // WM_DISPLAYCHANGE
                return 0;
            });
        };
        Loaded += (_, _) =>
        {
            // A WM_DPICHANGED during initial placement can supply a different suggested size.
            try { DesktopFrame.Place(this, display); }
            catch (System.ComponentModel.Win32Exception) { session.Close(); }
        };
        Closed += (_, _) => session.Close();
        PreviewKeyDown += (_, e) => session.KeyDown(e);
        surface.MouseRightButtonDown += (_, e) => { e.Handled = true; session.Escape(); };
        surface.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            session.Begin(this, ToPixel(e.GetPosition(surface)), e.ClickCount);
        };
        surface.MouseMove += (_, e) => session.Move(this, ToPixel(e.GetPosition(surface)));
        surface.MouseLeftButtonUp += (_, e) => session.Finish(this, ToPixel(e.GetPosition(surface)));
        surface.LostMouseCapture += (_, _) => session.Lost(this);
    }

    Point ToPixel(Point p) => ToPixel(p, Area, surface.RenderSize);

    internal static Point ToPixel(Point p, Rect area, Size view) => new(
        Math.Round(area.X + p.X * area.Width / Math.Max(1, view.Width)),
        Math.Round(area.Y + p.Y * area.Height / Math.Max(1, view.Height)));

    internal bool Grab() => surface.CaptureMouse();
    internal void Release() { if (surface.IsMouseCaptured) surface.ReleaseMouseCapture(); }
    internal void UpdateCursor(Cursor cursor) => surface.Cursor = cursor;
    internal void Refresh() => surface.InvalidateVisual();
    internal void ClearPanel() => floating.Children.Clear();

    internal void ShowPanel(Border panel, Rect target)
    {
        double scale = Scale;
        var local = Rect.Intersect(target, Area);
        if (local.IsEmpty) local = Area;
        var anchor = new Rect((local.X - Area.X) / scale, (local.Y - Area.Y) / scale,
            local.Width / scale, local.Height / scale);
        panel.MaxWidth = Math.Max(1, ActualWidth - 16);
        floating.Children.Add(panel);
        panel.Measure(new Size(panel.MaxWidth, double.PositiveInfinity));
        Point at = PanelPosition(RenderSize, panel.DesiredSize, anchor);
        Canvas.SetLeft(panel, at.X);
        Canvas.SetTop(panel, at.Y);
    }

    internal static Point PanelPosition(Size view, Size size, Rect selection)
    {
        const int gap = 12;
        double x = selection.Right - size.Width, y = selection.Bottom + gap;
        if (y + size.Height > view.Height - 8)
        {
            y = selection.Top - gap - size.Height;
            if (y < 8) y = view.Height - size.Height - 8;
        }
        return new Point(Math.Clamp(x, 8, Math.Max(8, view.Width - size.Width - 8)),
                         Math.Clamp(y, 8, Math.Max(8, view.Height - size.Height - 8)));
    }
}

internal sealed class CaptureSurface(CaptureSession session, Rect area) : FrameworkElement
{
    static readonly Brush shade = Frozen(110);
    static readonly Brush pill = Frozen(222);
    static readonly Typeface face = new("Segoe UI, Microsoft YaHei UI");
    static Brush Frozen(byte opacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb(opacity, 15, 23, 36));
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (RenderSize.Width < 1 || RenderSize.Height < 1) return;
        var document = session.Document;
        var r = document.Selection;
        double scale = area.Width / RenderSize.Width;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new ScaleTransform(1 / scale, RenderSize.Height / area.Height));
        dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
        dc.PushClip(new RectangleGeometry(area));
        if (!document.Selected)
        {
            dc.DrawRectangle(shade, null, area);
            Badge(dc, "拖动框选   ·   Ctrl+A 全屏   ·   F2 隐藏工具条   ·   Esc 退出", scale, area.Left + 16 * scale, area.Top + 16 * scale);
        }
        else if (!area.IntersectsWith(r)) dc.DrawRectangle(shade, null, area);
        else
        {
            var dim = new GeometryGroup { FillRule = FillRule.EvenOdd };
            dim.Children.Add(new RectangleGeometry(area));
            dim.Children.Add(new RectangleGeometry(r));
            dc.DrawGeometry(shade, null, dim);
            document.Paint(dc);
            if (session.Preview is { } preview)
            {
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawDrawing(preview);
                dc.Pop();
            }
            var accent = TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
            dc.DrawRectangle(null, new Pen(Brushes.White, 3 * scale), r);
            dc.DrawRectangle(null, new Pen(accent, 1.5 * scale), r);
            if (session.Mode == CaptureMode.Select)
            {
                var edge = new Pen(accent, 1.5 * scale);
                for (int row = 0; row <= 2; row++)
                    for (int col = 0; col <= 2; col++)
                        if (row != 1 || col != 1)
                            dc.DrawEllipse(Brushes.White, edge,
                                new Point(r.Left + col * r.Width / 2, r.Top + row * r.Height / 2),
                                3.5 * scale, 3.5 * scale);
            }
            var visible = Rect.Intersect(area, r);
            double top = visible.Top - 36 * scale;
            if (top < area.Top) top = visible.Top + 10 * scale;
            if (session.Dragging || (top < visible.Top && session.Mode == CaptureMode.Select))
                Badge(dc, $"{(int)r.Width} × {(int)r.Height} px", scale, visible.Left + 6 * scale, top);
        }
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    static void Badge(DrawingContext dc, string label, double scale, double x, double y)
    {
        var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face, 13 * scale, Brushes.White, 1);
        dc.DrawRoundedRectangle(pill, null, new Rect(x, y, text.Width + 20 * scale, text.Height + 10 * scale),
            5 * scale, 5 * scale);
        dc.DrawText(text, new Point(x + 10 * scale, y + 5 * scale));
    }
}
