using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

internal enum CaptureMode { Select, Pen, Arrow, Text, Mosaic }
[Flags]
internal enum Grip { New = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16 }

// All rectangles are half-open pixel ranges in the frozen bitmap. Moving a crop never
// moves a redaction away from the pixels it covered.
internal sealed class CaptureDocument
{
    readonly List<DrawingGroup> marks = new();
    internal BitmapSource Frame { get; }
    internal Rect Bounds { get; }
    internal Rect Selection { get; private set; } = Rect.Empty;
    internal bool Selected => !Selection.IsEmpty && Selection.Width > 0 && Selection.Height > 0;
    internal bool CanUndo => marks.Count > 0;
    internal CaptureDocument(BitmapSource frame)
    {
        Frame = frame;
        Bounds = new Rect(0, 0, frame.PixelWidth, frame.PixelHeight);
    }

    internal static Point Clamp(Point p, Rect r) => new(
        Math.Clamp(Math.Round(p.X), r.Left, r.Right), Math.Clamp(Math.Round(p.Y), r.Top, r.Bottom));

    internal static Int32Rect Pixels(Rect r) => new((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height);

    // The pointer reaches the last physical pixel, not the exclusive edge of the screen.
    // Snap both ends so a reverse drag reaches the same range as a forward one.
    internal static Point SnapEdge(Point p, Rect area) => new(
        area.Width > 1 && p.X == area.Right - 1 ? area.Right : p.X,
        area.Height > 1 && p.Y == area.Bottom - 1 ? area.Bottom : p.Y);

    internal Grip Hit(Point p, double radius)
    {
        var r = Selection;
        if (!Selected || !Rect.Inflate(r, radius, radius).Contains(p)) return Grip.New;
        double dx = Math.Min(radius, r.Width / 3), dy = Math.Min(radius, r.Height / 3);
        Grip x = p.X <= r.Left + dx ? Grip.Left : p.X >= r.Right - dx ? Grip.Right : Grip.New;
        Grip y = p.Y <= r.Top + dy ? Grip.Top : p.Y >= r.Bottom - dy ? Grip.Bottom : Grip.New;
        return (x | y) == Grip.New ? Grip.Move : x | y;
    }

    internal void Adjust(Grip grip, Rect initial, Point start, Point end)
    {
        end = Clamp(end, Bounds);
        if (grip == Grip.New)
        {
            Selection = new Rect(Clamp(start, Bounds), end);
            return;
        }
        if (initial.IsEmpty || initial.Width < 1 || initial.Height < 1) return;
        var d = end - start;
        double x = initial.Left, y = initial.Top, right = initial.Right, bottom = initial.Bottom;
        if (grip == Grip.Move)
        {
            Selection = new Rect(Math.Clamp(x + d.X, 0, Bounds.Width - initial.Width),
                Math.Clamp(y + d.Y, 0, Bounds.Height - initial.Height), initial.Width, initial.Height);
            return;
        }
        if ((grip & Grip.Left) != 0) x = Math.Clamp(x + d.X, 0, right - 1);
        if ((grip & Grip.Right) != 0) right = Math.Clamp(right + d.X, x + 1, Bounds.Width);
        if ((grip & Grip.Top) != 0) y = Math.Clamp(y + d.Y, 0, bottom - 1);
        if ((grip & Grip.Bottom) != 0) bottom = Math.Clamp(bottom + d.Y, y + 1, Bounds.Height);
        Selection = new Rect(x, y, right - x, bottom - y);
    }

    internal void Select(Rect rect) => Selection = Rect.Intersect(Bounds, rect);

    internal void Add(DrawingGroup mark)
    {
        if (!mark.Bounds.IsEmpty) marks.Add(mark);
    }

    internal void AddMosaic(Rect rect, int block)
    {
        rect.Intersect(Selection);
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1) return;
        // A finer second mask must never pull the original pixels through a previous one.
        bool overlap = marks.Exists(mark => mark.Bounds.IntersectsWith(rect));
        var source = overlap ? Compose(Pixels(rect)) : Frame;
        Add(CaptureMarks.Mosaic(source, rect, block, overlap));
    }

    internal void Undo()
    {
        if (CanUndo) marks.RemoveAt(marks.Count - 1);
    }

    internal void Paint(DrawingContext dc)
    {
        if (!Selected) return;
        dc.PushClip(new RectangleGeometry(Selection));
        foreach (var mark in marks) dc.DrawDrawing(mark);
        dc.Pop();
    }

    // Materialize the selection. A pin or a clipboard entry must not retain a live
    // CroppedBitmap referencing the entire desktop, or any editable layer behind a mask.
    internal BitmapSource Export()
    {
        if (!Selected) throw new InvalidOperationException("请先框选屏幕。");
        return Compose(Pixels(Selection));
    }

    BitmapSource Compose(Int32Rect area)
    {
        var crop = new CroppedBitmap(Frame, area);
        if (!CanUndo)
        {
            var copy = new WriteableBitmap(crop);
            copy.Freeze();
            return copy;
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(crop, new Rect(0, 0, area.Width, area.Height));
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            Paint(dc);
            dc.Pop();
        }
        var image = new RenderTargetBitmap(area.Width, area.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}

internal static class CaptureMarks
{
    static DrawingGroup Record(Action<DrawingContext> draw)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) draw(dc);
        group.Freeze();
        return group;
    }

    static Pen Stroke(Brush color, double width) => new(color, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    internal static DrawingGroup Ink(List<Point> path, Brush color, double width) => Record(dc =>
    {
        if (path.Count == 0) return;
        if (path.Count == 1)
        {
            dc.DrawEllipse(color, null, path[0], width / 2, width / 2);
            return;
        }
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(path[0], false, false);
            for (int i = 1; i < path.Count; ++i) g.LineTo(path[i], true, true);
        }
        dc.DrawGeometry(null, Stroke(color, width), line);
    });

    internal static DrawingGroup Arrow(Point start, Point tip, Brush color, double width) => Record(dc =>
    {
        var unit = tip - start;
        if (unit.Length < 2) return;
        double length = Math.Min(unit.Length * 0.7, width * 5.5);
        unit.Normalize();
        Point root = tip - length * unit;
        Vector side = new Vector(-unit.Y, unit.X) * length * 0.45;
        dc.DrawLine(Stroke(color, width), start, root + unit * length * 0.25);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(tip, true, true);
            g.LineTo(root + side, true, false);
            g.LineTo(root - side, true, false);
        }
        dc.DrawGeometry(color, null, head);
    });

    internal static DrawingGroup Label(Point at, string text, Brush color, double fontSize, Rect area) =>
        Record(dc =>
        {
            var line = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal,
                    FontWeights.SemiBold, FontStretches.Normal), fontSize, color, 1)
            {
                MaxTextWidth = Math.Max(fontSize, Math.Min(area.Width, Math.Max(10 * fontSize, area.Right - at.X)))
            };
            var origin = new Point(Math.Max(area.Left, Math.Min(at.X, area.Right - line.Width)),
                Math.Max(area.Top, Math.Min(at.Y, area.Bottom - line.Height)));
            var outline = line.BuildGeometry(origin);
            var edge = color == Brushes.White || color == Brushes.Gold ? Brushes.Black : Brushes.White;
            dc.DrawGeometry(color, Stroke(edge, Math.Max(1, fontSize / 12)), outline);
            dc.DrawGeometry(color, null, outline);
        });

    // Average each tile from the frozen BGR pixels. Store just one color per tile,
    // never a second full-resolution bitmap per undo step. Limit the temporary row buffer.
    internal static DrawingGroup Mosaic(BitmapSource source, Rect rect, int block, bool local = false)
    {
        var area = CaptureDocument.Pixels(rect);
        if (local) { area.X = 0; area.Y = 0; }
        if (area.Width < 1 || area.Height < 1 || block < 2) throw new ArgumentOutOfRangeException(nameof(rect));
        int columns = Math.Max(1, area.Width / block), rows = Math.Max(1, area.Height / block);
        // Extend the last tile to cover any remainder. This keeps sample and display
        // boundaries identical, and avoids exposing a thin stripe of 1-pixel tiles.
        int w = (area.Width + block - 1) / block;
        int height = (area.Height + block - 1) / block;
        var colors = new int[w * height];
        int stride = area.Width * 4;
        var strip = new int[area.Width * (area.Height - (rows - 1) * block)];
        for (int y = 0; y < rows; ++y)
        {
            int top = y * block, h = y == rows - 1 ? area.Height - top : block;
            source.CopyPixels(new Int32Rect(area.X, area.Y + top, area.Width, h), strip, stride, 0);
            for (int x = 0; x < columns; ++x)
            {
                int left = x * block, right = x == columns - 1 ? area.Width : left + block;
                int count = h * (right - left), r = 0, g = 0, b = 0;
                for (int j = 0; j < h; ++j)
                    for (int i = left + j * area.Width; i < right + j * area.Width; ++i)
                    {
                        int pixel = strip[i];
                        b += pixel & 255;
                        g += (pixel >> 8) & 255;
                        r += (pixel >> 16) & 255;
                    }
                colors[y * w + x] = (r / count << 16) | (g / count << 8) | (b / count);
            }
            if (columns != w) colors[y * w + columns] = colors[y * w + columns - 1];
        }
        if (rows != height) Array.Copy(colors, (rows - 1) * w, colors, rows * w, w);
        var tiles = BitmapSource.Create(w, height, 96, 96, PixelFormats.Bgr32, null, colors, w * 4);
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(rect) };
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var dc = group.Open()) dc.DrawImage(tiles, new Rect(rect.TopLeft, new Size(w * block, height * block)));
        group.Freeze();
        return group;
    }
}
