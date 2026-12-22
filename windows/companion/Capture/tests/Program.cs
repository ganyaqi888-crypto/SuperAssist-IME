using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace SuperAssist;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        DocumentChecks.Run();
        OcrChecks.Run(Array.IndexOf(args, "--stress") >= 0);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/Capture.Tests;component/Studio.xaml", UriKind.Relative) });
        var frame = Synthetic();
        Outputs(frame);
        Layout(frame);
        Callback(frame);
        app.Shutdown();
    }

    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    static DesktopFrame Synthetic()
    {
        using var bitmap = new Drawing.Bitmap(960, 540, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.Clear(Drawing.Color.SkyBlue);
            g.FillRectangle(Drawing.Brushes.White, 140, 70, 600, 330);
            g.FillRectangle(Drawing.Brushes.DarkSlateBlue, 180, 120, 180, 24);
            for (int y = 181; y < 356; y += 32)
                g.FillRectangle(Drawing.Brushes.LightSteelBlue, 180, y, 500, 14);
        }
        Drawing.Rectangle area = new(-960, 0, 960, 540);
        // Feed the production BitBlt path a memory DC containing only generated pixels.
        nint dc = CreateCompatibleDC(0), handle = bitmap.GetHbitmap();
        nint before = SelectObject(dc, handle);
        try
        {
            Require(dc != 0 && before != 0, "No synthetic memory DC");
            var pixels = DesktopFrame.CopyFromDc(dc, new Drawing.Rectangle(0, 0, 960, 540));
            for (int i = 0; i < 160; ++i)
            {
                var copy = DesktopFrame.CopyFromDc(dc, new Drawing.Rectangle(180, 120, 72, 16));
                int[] value = new int[1];
                copy.CopyPixels(new Int32Rect(0, 0, 1, 1), value, 4, 0);
                Require((value[0] & 0xFFFFFF) == (Drawing.Color.DarkSlateBlue.ToArgb() & 0xFFFFFF), "BitBlt pixel mismatch");
            }
            Console.WriteLine("161 native BitBlt captures from synthetic memory DC OK");
            return new(area, [area], pixels);
        }
        finally
        {
            SelectObject(dc, before);
            DeleteObject(handle);
            DeleteDC(dc);
        }
    }

    static void Outputs(DesktopFrame frame)
    {
        // DataObject only. Never open or mutate the system clipboard.
        var doc = new CaptureDocument(frame.Pixels);
        doc.Select(new Rect(150, 75, 531, 200));
        var pixels = doc.Export();
        int[] sample = new int[1];
        pixels.CopyPixels(new Int32Rect(31, 46, 1, 1), sample, 4, 0);
        Require((sample[0] & 0xFFFFFF) == (Drawing.Color.DarkSlateBlue.ToArgb() & 0xFFFFFF), "GDI copy lifetime or orientation");
        var data = CaptureOutput.Data(pixels, null);
        Require(data.GetDataPresent("SuperAssist.Library", false) && data.ContainsImage() &&
            data.GetImage()?.PixelWidth == 531 && !data.ContainsText(), "Image data object");
        var text = CaptureOutput.Data(null, "文字 OCR");
        Require(text.GetDataPresent("SuperAssist.Library", false) && text.GetText() == "文字 OCR" &&
            !text.ContainsImage(), "Text data object");
        var temp = Directory.CreateTempSubdirectory("CapturePNG-");
        var path = Path.Combine(temp.FullName, "测试.png");
        try
        {
            CaptureOutput.WritePng(frame.Pixels, path);
            CaptureOutput.WritePng(pixels, path);
            using var file = File.OpenRead(path);
            var image = new PngBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Require(image.PixelWidth == pixels.PixelWidth && image.PixelHeight == pixels.PixelHeight &&
                temp.GetFiles().Length == 1, "PNG save/replace");
        }
        finally { File.Delete(path); temp.Delete(); }
        Console.WriteLine("Detached GDI bitmap, memory clipboard objects, PNG save and replace OK");
    }

    static void Layout(DesktopFrame frame)
    {
        var session = new CaptureSession(frame, _ => { }, () => { });
        var doc = session.Document;
        doc.Select(new Rect(110, 55, 652, 364));
        doc.Add(CaptureMarks.Arrow(new(570, 112), new(375, 135), Brushes.Crimson, 4));
        doc.Add(CaptureMarks.Label(new(320, 208), "示例文字", Brushes.Crimson, 27, doc.Selection));
        doc.Add(CaptureMarks.Mosaic(doc.Frame, new Rect(200, 286, 235, 46), 12));
        var bar = new CaptureBar(session);
        int iterations = 0;
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        foreach (int width in new[] { 360, 480, 640, 960, 1280 })
        {
            var view = new Size(width, 540);
            var monitor = new Rect(800, 75, width * scale, 540 * scale);
            var point = new Point(162 / scale, 329 / scale);
            Require(CaptureOverlay.ToPixel(point, monitor, view) == new Point(962, 404), "Wrong DPI mapping");
            Require(CaptureOverlay.ToPixel(new Point(-23 / scale, 400 / scale), monitor, view) == new Point(777, 475),
                "Cross-display drag must leave the source view");
            bar.MaxWidth = width - 16;
            bar.Measure(new Size(bar.MaxWidth, double.PositiveInfinity));
            var size = bar.DesiredSize;
            bar.Arrange(new Rect(size));
            bar.UpdateLayout();
            Require(size.Width <= width - 16 && size.Height <= 180, "Toolbar doesn't fit");
            foreach (FrameworkElement button in ((WrapPanel)bar.Child).Children)
                Require(button.ActualWidth >= 30 && button.ActualHeight >= 30 &&
                    new Rect(size).Contains(button.TransformToAncestor(bar).TransformBounds(new Rect(button.RenderSize))), "Clipped control");
            foreach (var box in new[] { new Rect(0, 0, 5, 5), new Rect(width - 70, 484, 70, 56), new Rect(view) })
            {
                var at = CaptureOverlay.PanelPosition(view, size, box);
                Require(new Rect(view).Contains(new Rect(at, size)), "Panel overflow");
                var fit = CapturePin.Fit(new Drawing.Rectangle(-width, -50, width, 540),
                    new Drawing.Point(-34, 401), width > 640 ? 221 : 5100, width > 640 ? 130 : 3200, scale);
                Require(new Drawing.Rectangle(-width, -50, width, 540).Contains(fit), "Off-screen pin");
                ++iterations;
            }
        }
        // Render actual WPF controls with a synthetic desktop, without showing any window.
        var canvas = new Canvas();
        canvas.Children.Add(new Image { Source = frame.Pixels });
        var surface = new CaptureSurface(session, doc.Bounds) { Width = 960, Height = 540 };
        canvas.Children.Add(surface);
        bar.MaxWidth = 944;
        canvas.Children.Add(bar);
        Canvas.SetTop(bar, 432);
        Canvas.SetLeft(bar, 48);
        canvas.Measure(doc.Bounds.Size);
        canvas.Arrange(doc.Bounds);
        canvas.UpdateLayout();
        var preview = new RenderTargetBitmap(960, 540, 96, 96, PixelFormats.Pbgra32);
        preview.Render(canvas);
        preview.Freeze();
        if (Environment.GetEnvironmentVariable("CAPTURE_TEST_PREVIEW") == "1")
            CaptureOutput.WritePng(preview, Path.Combine(AppContext.BaseDirectory, "preview.png"));
        Console.WriteLine($"Toolbar, pin and panel placement OK, {iterations} cases, offscreen preview rendered");
    }

    static void Callback(DesktopFrame frame)
    {
        int sent = 0, ended = 0;
        var session = new CaptureSession(frame, text =>
        {
            Require(ended == 1 && text == "Hello 世界", "Callback order or contents");
            sent++;
        }, () => ++ended);
        session.Translate(" ");
        session.Translate("Hello 世界");
        session.Translate("again");
        session.Close();
        Require(sent == 1 && ended == 1, "Callback count");
        Console.WriteLine("Translation callback delivered exact text once after close");
    }
}
