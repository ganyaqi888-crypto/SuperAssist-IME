using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Drawing.Rectangle;

namespace SuperAssist;

// STA, entirely in memory. Never invoke DesktopFrame.Freeze or place a window here.
internal static class DocumentChecks
{
    internal static void Run()
    {
        var timer = Stopwatch.StartNew();
        var frame = Pattern(320, 180);
        CheckSelection(frame);
        CheckMarks(frame);
        CheckLarge();
        long pixels = CheckMosaic(frame);
        Console.WriteLine($"Document OK, {pixels:N0} mosaic export pixels checked, {timer.ElapsedMilliseconds} ms total");
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static BitmapSource Pattern(int w, int h)
    {
        int[] data = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                data[y * w + x] = ((x * 3 + y * 13) & 255) << 16 | ((y * 5) & 255) << 8 | (x & 255);
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data, w * 4);
        image.Freeze();
        return image;
    }

    static int[] Read(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var result = new int[image.PixelWidth * image.PixelHeight];
        converted.CopyPixels(result, image.PixelWidth * 4, 0);
        return result;
    }

    static void CheckSelection(BitmapSource frame)
    {
        var doc = new CaptureDocument(frame);
        Rectangle[] screens = { new(-128, -72, 128, 180), new(0, 0, 192, 108) };
        var desktop = new DesktopFrame(Rectangle.Union(screens[0], screens[1]), screens, frame);
        Require(desktop.Area(screens[0]) == new Rect(0, 0, 128, 180) &&
                desktop.Area(screens[1]) == new Rect(128, 72, 192, 108), "Negative monitor origin");
        var a = desktop.Snap(new Point(0, 0));
        var z = desktop.Snap(new Point(319, 179));
        Require(new Rect(a, z) == doc.Bounds && new Rect(z, a) == doc.Bounds, "Physical screen edge lost");
        Require(desktop.Snap(new Point(127, 179)) == new Point(128, 180), "Left screen edge lost");
        Require(CaptureDocument.SnapEdge(new Point(90, 67), new Rect(50, 40, 41, 28)) == new Point(91, 68),
            "Mosaic edge lost");
        doc.Adjust(Grip.New, Rect.Empty, new Point(155, 102), new Point(99, 80));
        var cross = doc.Export();
        var actual = Read(cross);
        var source = Read(frame);
        Require(cross.IsFrozen && cross is not CroppedBitmap && cross.PixelWidth == 56 && cross.PixelHeight == 22,
                "Cross-screen crop must be detached");
        for (int y = 0; y < 22; y++)
            Require(actual.AsSpan(y * 56, 56).SequenceEqual(source.AsSpan((80 + y) * 320 + 99, 56)),
                    "Cross-screen pixel mismatch");
        doc.Select(new Rect(-10, -10, 12, 11));
        Require(doc.Selection == new Rect(0, 0, 2, 1), "Selection clipping");
        doc.Select(Rect.Empty);
        bool refused = false;
        try { doc.Export(); }
        catch (InvalidOperationException) { refused = true; }
        Require(refused, "Empty crop exported");

        const int seed = 39873, rounds = 20000;
        var rng = new Random(seed);
        Grip[] grips = { Grip.Left, Grip.Right, Grip.Top, Grip.Bottom, Grip.Left | Grip.Top,
            Grip.Left | Grip.Bottom, Grip.Right | Grip.Top, Grip.Right | Grip.Bottom, Grip.Move };
        for (int i = 0; i < rounds; i++)
        {
            int x = rng.Next(320), y = rng.Next(180);
            int right = rng.Next(x + 1, 321), bottom = rng.Next(y + 1, 181);
            doc.Adjust(Grip.New, Rect.Empty, new Point(x, bottom), new Point(right, y));
            Rect from = doc.Selection;
            Require(from == new Rect(x, y, right - x, bottom - y), "Inverted drag");
            Grip grip = grips[i % grips.Length];
            var start = new Point(grip.HasFlag(Grip.Left) ? x : grip.HasFlag(Grip.Right) ? right : (x + right) / 2.0,
                grip.HasFlag(Grip.Top) ? y : grip.HasFlag(Grip.Bottom) ? bottom : (y + bottom) / 2.0);
            Require(doc.Hit(start, 6) == grip, "Grip hit test");
            var end = new Point(rng.Next(-80, 400), rng.Next(-80, 260));
            var anchor = CaptureDocument.Clamp(start, doc.Bounds);
            doc.Adjust(grip, from, anchor, end);
            var to = doc.Selection;
            Require(doc.Selected && doc.Bounds.Contains(to) && to.Width >= 1 && to.Height >= 1, "Invalid adjusted crop");
            var delta = CaptureDocument.Clamp(end, doc.Bounds) - anchor;
            if (grip == Grip.Move)
                Require(from.Size == to.Size && to.X == Math.Clamp(x + delta.X, 0, 320 - from.Width)
                    && to.Y == Math.Clamp(y + delta.Y, 0, 180 - from.Height), "Moving crop failed");
            else
                Require(to.Left == (grip.HasFlag(Grip.Left) ? Math.Clamp(x + delta.X, 0, right - 1) : x)
                    && to.Right == (grip.HasFlag(Grip.Right) ? Math.Clamp(right + delta.X, x + 1, 320) : right)
                    && to.Top == (grip.HasFlag(Grip.Top) ? Math.Clamp(y + delta.Y, 0, bottom - 1) : y)
                    && to.Bottom == (grip.HasFlag(Grip.Bottom) ? Math.Clamp(bottom + delta.Y, y + 1, 180) : bottom),
                    "Resize drifted from target or fixed edge");
        }
        Console.WriteLine($"Document geometry OK, seed {seed}, {rounds:N0} drags, {grips.Length} grips, 2 displays");
    }

    static void CheckMarks(BitmapSource frame)
    {
        var doc = new CaptureDocument(frame);
        var area = new Rect(24, 16, 264, 148);
        doc.Select(area);
        doc.Add(CaptureMarks.Arrow(new Point(60, 60), new Point(60, 60), Brushes.Red, 5));
        doc.Add(CaptureMarks.Ink(new List<Point>(), Brushes.Red, 5));
        Require(!doc.CanUndo, "Empty marks recorded");
        var marks = new[]
        {
            CaptureMarks.Ink(new() { new(44, 40) }, Brushes.Red, 8),
            CaptureMarks.Ink(new() { new(32, 80), new(90, 52), new(170, 84) }, Brushes.Blue, 4),
            CaptureMarks.Arrow(new(64, 130), new(246, 126), Brushes.Gold, 6),
            CaptureMarks.Label(new(115, 24), "标注 Test 123", Brushes.White, 20, area),
            CaptureMarks.Mosaic(frame, new Rect(45, 96, 144, 48), 12)
        };
        var history = new Stack<int[]>();
        foreach (var mark in marks)
        {
            var before = Read(doc.Export());
            history.Push(before);
            doc.Add(mark);
            var after = doc.Export();
            Require(doc.CanUndo && after.IsFrozen && !before.AsSpan().SequenceEqual(Read(after)), "Invisible mark");
        }
        var saved = doc.Export();
        var expected = Read(saved);
        CheckPng(saved, expected);
        doc.Select(new Rect(72, 108, 80, 32));
        var smaller = Read(doc.Export());
        for (int y = 0; y < 32; y++)
            Require(smaller.AsSpan(y * 80, 80).SequenceEqual(expected.AsSpan((92 + y) * 264 + 48, 80)),
                "Changing crop shifted a mosaic");
        doc.Select(area);
        while (history.Count > 0)
        {
            doc.Undo();
            Require(history.Pop().AsSpan().SequenceEqual(Read(doc.Export())), "Undo did not restore pixels");
        }
        doc.Undo();
        Require(!doc.CanUndo && expected.AsSpan().SequenceEqual(Read(saved)), "Export changed after undo");
        doc.AddMosaic(new Rect(55, 32, 80, 70), 16);
        var masked = Read(doc.Export());
        doc.AddMosaic(new Rect(56, 33, 1, 1), 6);
        doc.AddMosaic(new Rect(72, 33, 10, 10), 6);
        Require(masked.AsSpan().SequenceEqual(Read(doc.Export())), "A second mask restored original pixels");
        doc.Undo();
        doc.Undo();
        doc.Undo();
        Require(!doc.CanUndo, "Mosaic undo stack");
        Console.WriteLine($"Document marks OK, {marks.Length} layers, re-crop, undo and PNG round trip");
    }

    static void CheckPng(BitmapSource image, int[] expected)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        stream.Position = 0;
        var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        Require(decoded.PixelWidth == image.PixelWidth && decoded.PixelHeight == image.PixelHeight &&
                expected.AsSpan().SequenceEqual(Read(decoded)), "PNG did not preserve pixels");
    }

    static long CheckMosaic(BitmapSource frame)
    {
        var doc = new CaptureDocument(frame);
        doc.Select(doc.Bounds);
        var original = Read(frame);
        long checkedPixels = 0;
        var cases = new[] { (1, 1, 16), (7, 5, 8), (240, 128, 16), (37, 23, 8), (161, 87, 12),
            (129, 96, 16), (128, 97, 16), (303, 159, 16), (1, 57, 12), (105, 1, 12) };
        foreach (var (w, h, block) in cases)
        {
            const int x0 = 17, y0 = 21;
            int[] expected = (int[])original.Clone();
            // No tiny edge tiles. The final complete block absorbs any remainder.
            int right = x0 + w, bottom = y0 + h;
            for (int t = y0, b; t < bottom; t = b)
            {
                b = bottom - t < 2 * block ? bottom : t + block;
                for (int l = x0, r; l < right; l = r)
                {
                    r = right - l < 2 * block ? right : l + block;
                    int count = (r - l) * (b - t), color = unchecked((int)0xFF000000);
                    for (int shift = 0; shift <= 16; shift += 8)
                    {
                        long sum = 0;
                        for (int y = t; y < b; y++)
                            for (int x = l; x < r; x++)
                                sum += (original[y * frame.PixelWidth + x] >> shift) & 255;
                        color |= (int)(sum / count) << shift;
                    }
                    for (int y = t; y < b; y++) Array.Fill(expected, color, y * frame.PixelWidth + l, r - l);
                }
            }
            doc.Add(CaptureMarks.Mosaic(frame, new Rect(x0, y0, w, h), block));
            var actual = Read(doc.Export());
            for (int p = 0; p < expected.Length; p++)
                if (actual[p] != expected[p])
                    throw new InvalidOperationException($"Mosaic {w}x{h}/{block} at {p % frame.PixelWidth},{p / frame.PixelWidth}: expected {expected[p]:X8}, got {actual[p]:X8}");
            checkedPixels += expected.Length;
            doc.Undo();
        }
        Console.WriteLine($"Document mosaic OK, {cases.Length} patterns including uneven edges");
        return checkedPixels;
    }

    static void CheckLarge()
    {
        var timer = Stopwatch.StartNew();
        var frame = Pattern(3840, 2160);
        var doc = new CaptureDocument(frame);
        doc.Select(doc.Bounds);
        const int count = 20000;
        var path = new List<Point>(count);
        for (int i = 0; i < count; i++)
            path.Add(new Point(10 + i * 3820.0 / count, 1080 + 800 * Math.Sin(i * 0.002)));
        doc.Add(CaptureMarks.Mosaic(frame, doc.Bounds, 16));
        doc.Add(CaptureMarks.Ink(path, Brushes.Red, 5));
        var result = doc.Export();
        Require(result.PixelWidth == 3840 && result.PixelHeight == 2160 && result.IsFrozen, "4K export");
        var sample = new int[1];
        result.CopyPixels(new Int32Rect(10, 1080, 1, 1), sample, 4, 0);
        Require(sample[0] == unchecked((int)0xFFFF0000), "Long stroke not rendered");
        Console.WriteLine($"Document 3840x2160 mosaic + {count:N0} stroke points OK in {timer.ElapsedMilliseconds} ms");
    }
}
