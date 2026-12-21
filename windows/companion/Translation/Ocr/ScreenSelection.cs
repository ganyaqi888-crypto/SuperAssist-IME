using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Only create the overlay after pressing 屏幕框选. No desktop bitmap is taken
// until the user completes a selection. Coordinates are physical virtual-screen
// pixels throughout (the application manifest declares PerMonitorV2).
internal sealed class ScreenSelection : Form
{
    private readonly Rectangle desktop = SystemInformation.VirtualScreen;
    private Point? start;
    private Rectangle area;

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    internal static Rectangle Clip(Rectangle bounds, Point a, Point b) =>
        Rectangle.Intersect(bounds, Rectangle.FromLTRB(
            Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));

    public ScreenSelection()
    {
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Bounds = desktop;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = Color.Black;
        Opacity = 0.34;
        Cursor = Cursors.Cross;
        Shown += (_, _) => Bounds = desktop;
        Deactivate += (_, _) => { if (DialogResult == DialogResult.None) DialogResult = DialogResult.Cancel; };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        };
        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) { DialogResult = DialogResult.Cancel; return; }
            start = PointToScreen(e.Location);
            Capture = true;
        };
        MouseMove += (_, e) =>
        {
            if (start is not { } a) return;
            area = Clip(desktop, a, PointToScreen(e.Location));
            Invalidate();
        };
        MouseUp += (_, e) =>
        {
            if (start is not { } a || e.Button != MouseButtons.Left) return;
            area = Clip(desktop, a, PointToScreen(e.Location));
            Capture = false;
            start = null;
            DialogResult = area.Width >= 5 && area.Height >= 5 ? DialogResult.OK : DialogResult.Cancel;
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (start == null)
        {
            var location = PointToClient(Screen.FromPoint(MousePosition).WorkingArea.Location);
            e.Graphics.DrawString("拖动选择识字区域    ·    Esc 或右键取消", Font, Brushes.White,
                location.X + 30, location.Y + 30);
            return;
        }
        var relative = RectangleToClient(area);
        using var pen = new Pen(Color.White, 3);
        e.Graphics.DrawRectangle(pen, relative);
    }

    public BitmapSource? Pick()
    {
        if (ShowDialog() != DialogResult.OK) return null;
        Hide();
        DwmFlush();
        if (SystemInformation.VirtualScreen != desktop || !desktop.Contains(area))
            throw new System.IO.InvalidDataException("显示器布局发生变化，请重新选择。");
        LocalOcr.CheckSize(area.Width, area.Height);
        using var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(image))
            g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
        var data = image.LockBits(new Rectangle(Point.Empty, area.Size), ImageLockMode.ReadOnly, image.PixelFormat);
        try
        {
            var frame = BitmapSource.Create(area.Width, area.Height, 96, 96,
                System.Windows.Media.PixelFormats.Bgr32, null, data.Scan0, checked(data.Stride * area.Height), data.Stride);
            frame.Freeze();
            return frame;
        }
        finally { image.UnlockBits(data); }
    }
}
