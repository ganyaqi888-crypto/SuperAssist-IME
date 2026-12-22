using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Screen = System.Windows.Forms.Screen;

namespace SuperAssist;

internal static class CaptureOutput
{
    // Keep this marker on both the explicit buttons and native selection copy/cut.
    internal static void Mark(IDataObject data) => data.SetData("SuperAssist.Library", "Capture", false);

    internal static DataObject Data(BitmapSource? image, string? text)
    {
        var data = new DataObject();
        // The companion's history/sync listener recognizes this internal marker.
        Mark(data);
        if (image != null) data.SetImage(image);
        else data.SetText(text ?? "");
        return data;
    }

    internal static void Copy(BitmapSource image) => Clipboard.SetDataObject(Data(image, null), true);
    internal static void CopyText(string text) => Clipboard.SetDataObject(Data(null, text), true);

    internal static bool Save(Window owner, BitmapSource image)
    {
        var picker = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = $"截图-{DateTime.Now:yyyyMMdd-HHmmss}.png",
            DefaultExt = ".png",
            OverwritePrompt = true
        };
        if (picker.ShowDialog(owner) != true) return false;
        string path = picker.FileName;
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请使用 .png 文件名保存。");
        WritePng(image, path);
        return true;
    }

    internal static void WritePng(BitmapSource image, string path)
    {
        // Finish the encode before replacing a user-confirmed destination.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file) encoder.Save(file);
            File.Move(tmp, path, true);
        }
        catch { File.Delete(tmp); throw; }
    }

    internal static void Error(Window? owner, string text)
    {
        if (owner?.IsVisible == true)
            MessageBox.Show(owner, text, "截图", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(text, "截图", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

// No owner or event handlers from the selection session. Only the flattened crop survives.
internal sealed class CapturePin : Window
{
    readonly BitmapSource pixels;

    internal CapturePin(BitmapSource image, Drawing.Rectangle initial)
    {
        pixels = image;
        Title = "截图贴图";
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var preview = new Image { Source = image, Stretch = Stretch.Fill, Cursor = Cursors.SizeAll };
        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
        Content = preview;
        var menu = new ContextMenu();
        void Item(string label, string shortcut, Action action)
        {
            var item = new MenuItem { Header = label, InputGestureText = shortcut };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("复制图片", "Ctrl+C", Copy);
        Item("另存为", "Ctrl+S", Save);
        Item("原始大小", "双击", Reset);
        menu.Items.Add(new Separator());
        Item("关闭贴图", "Esc", Close);
        preview.ContextMenu = menu;
        SourceInitialized += (_, _) => Position(initial.Location, 1);
        Loaded += (_, _) => Position(initial.Location, 1);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) Reset();
            else if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { } // Released before the drag loop started.
            }
        };
        MouseWheel += (_, e) =>
        {
            var here = PointToScreen(new Point());
            var scale = ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX / pixels.PixelWidth;
            Position(new((int)here.X, (int)here.Y), scale * (e.Delta > 0 ? 1.15 : 1 / 1.15));
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) Copy();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) Save();
        };
    }

    void Reset()
    {
        var here = PointToScreen(new Point());
        Position(new((int)here.X, (int)here.Y), 1);
    }

    void Position(Drawing.Point point, double scale)
    {
        var area = Screen.FromPoint(point).WorkingArea;
        var fit = Fit(area, point, pixels.PixelWidth, pixels.PixelHeight, scale);
        try { DesktopFrame.Place(this, fit); }
        catch (System.ComponentModel.Win32Exception) when (IsLoaded) { Close(); }
    }

    internal static Drawing.Rectangle Fit(Drawing.Rectangle area, Drawing.Point point, int w, int h, double scale)
    {
        double max = Math.Min(area.Width / (double)w, area.Height / (double)h);
        scale = Math.Clamp(scale, Math.Min(max, Math.Max(0.05, 36.0 / Math.Max(w, h))), max);
        int width = Math.Clamp((int)Math.Round(w * scale), 1, area.Width);
        int height = Math.Clamp((int)Math.Round(h * scale), 1, area.Height);
        return new(Math.Clamp(point.X, area.Left, area.Right - width),
                   Math.Clamp(point.Y, area.Top, area.Bottom - height), width, height);
    }

    void Copy()
    {
        try { CaptureOutput.Copy(pixels); }
        catch (Exception) { CaptureOutput.Error(this, "无法复制图片，请稍后重试。"); }
    }

    void Save()
    {
        try { CaptureOutput.Save(this, pixels); }
        catch (Exception) { CaptureOutput.Error(this, "无法保存 PNG，请检查文件名和目录权限。"); }
    }
}
