using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SuperAssist;

internal static class PicturePressure
{
    private static BitmapSource Draw()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 832, 204));
            string[] lines = ["请确认订单数量", "Order total USD 123.45", "预计发货日期"];
            for (int i = 0; i < lines.Length; i++)
            {
                var label = new FormattedText(lines[i], CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei"), 36, Brushes.Black, 1);
                dc.DrawText(label, new Point(24, 10 + i * 62));
            }
        }
        var image = new RenderTargetBitmap(832, 204, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    public static void Run(string models)
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            try
            {
                var page = Draw();
                var clock = Stopwatch.StartNew();
                using var ocr = new LocalOcr(Path.Combine(models,"ocr"));
                const int rounds = 36;
                const string amount = "Order total USD 123.45";
                string expected = string.Join(Environment.NewLine, "请确认订单数量", amount, "预计发货日期");
                for (int i = 0; i < rounds; i++)
                {
                    BitmapSource region = i % 2 == 0 ? page :
                        new CroppedBitmap(page, new Int32Rect(15, 63, 690, 66));
                    region.Freeze();
                    var result = System.Threading.Tasks.Task.Run(() => ocr.Read(region, default)).GetAwaiter().GetResult();
                    if (result != (i % 2 == 0 ? expected : amount))
                        throw new InvalidDataException("Unexpected OCR result: "+result);
                }
                var blank = BitmapSource.Create(400, 180, 96, 96, PixelFormats.Bgr32, null,
                    new byte[400 * 180 * 4], 400 * 4);
                if (ocr.Read(blank, default) != "") throw new InvalidDataException("Nonempty blank image.");
                try
                {
                    ocr.Read(page, new CancellationToken(true));
                    throw new InvalidDataException("OCR continued after cancellation.");
                }
                catch (OperationCanceledException) { }
                Console.WriteLine($"{rounds} synthetic images in {clock.ElapsedMilliseconds}ms");
            }
            catch(Exception ex) { issue = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (issue != null) throw issue;
    }
}
