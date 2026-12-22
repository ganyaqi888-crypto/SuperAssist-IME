using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SuperAssist;

// Run on an STA thread with Windows Simplified Chinese and English OCR language packs.
// Synthetic images only, no desktop capture, clipboard or file access.
internal static class OcrChecks
{
    internal static void Run(bool stress = false)
    {
        var sample = Sample("Windows Computer 2026");
        try
        {
            Read(sample, new CancellationToken(true));
            throw new Exception("OCR ignored cancellation.");
        }
        catch (OperationCanceledException) { }
        ExpectFailure(Sample("", 6, 6), "过小");
        ExpectFailure(Sample("", 6000, 9), "过长");
        try
        {
            string english = Read(sample);
            Console.WriteLine("OCR English = " + english);
            if (!english.Contains("Windows Computer 2026", StringComparison.Ordinal))
                throw new Exception("OCR failed to read the synthetic English image.");
            var chinese = Read(Sample("超级助手\n文字识别", 345, 155));
            Console.WriteLine("OCR Chinese = " + chinese);
            if (!chinese.Contains("超级助手") || !chinese.Contains("文字识别") || !chinese.Contains(Environment.NewLine))
                throw new Exception("OCR failed to preserve Chinese lines.");
            string mixed = Read(Sample("超级助手 Microsoft Windows 使用2026版", 410, 40, 16, 9));
            if (!mixed.Contains("Microsoft Windows"))
                throw new Exception("OCR inserted spaces inside a Latin word.");
            if (!Read(Sample("文字识别", 1923, 57, 32, 9)).Contains("文字识别"))
                throw new Exception("OCR missed a short label in a wide selection.");
            ExpectFailure(Sample(""), "没有识别到文字");
            string large = Read(Sample("Windows Computer 2026", 5000, 150));
            if (!large.Contains("2026", StringComparison.Ordinal))
                throw new Exception("OCR failed to handle a large image.");
            if (stress) Stress(sample, Sample("超级助手\n文字识别", 345, 155));
        }
        catch (InvalidOperationException e) when (e.Message.Contains("未找到可用的 OCR 语言包"))
        {
            Console.WriteLine("OCR recognition checks skipped. " + e.Message);
        }
    }

    static void Stress(BitmapSource english, BitmapSource chinese)
    {
        using var process = Process.GetCurrentProcess();
        var watch = Stopwatch.StartNew();
        int reads = 0, cancels = 0;
        for (int batch = 0; batch < 10; batch++)
        {
            using var cancel = new CancellationTokenSource();
            var jobs = new Task<string>[24];
            for (int i = 0; i < jobs.Length; i++)
                jobs[i] = CaptureOcr.RecognizeAsync(i % 2 == 0 ? english : chinese,
                    i % 6 == 5 ? cancel.Token : CancellationToken.None);
            cancel.CancelAfter(10 + batch);
            for (int i = 0; i < jobs.Length; i++)
            {
                try
                {
                    string result = jobs[i].GetAwaiter().GetResult();
                    if (!result.Contains(i % 2 == 0 ? "Windows Computer 2026" : "超级助手"))
                        throw new InvalidOperationException("OCR result mismatch under load");
                    ++reads;
                }
                catch (OperationCanceledException) when (i % 6 == 5) { ++cancels; }
            }
            process.Refresh();
            Console.WriteLine($"OCR batch {batch + 1}: handles={process.HandleCount}, private={process.PrivateMemorySize64 / 1048576} MiB");
        }
        if (reads < 200 || cancels == 0) throw new InvalidOperationException("OCR queue stress failed");
        Console.WriteLine($"OCR stress: {reads} correct, {cancels} canceled in {watch.ElapsedMilliseconds} ms");
    }

    private static void ExpectFailure(BitmapSource image, string message)
    {
        try { Read(image); }
        catch (InvalidOperationException e) when (e.Message.Contains(message)) { return; }
        throw new Exception("Expected an OCR failure containing " + message);
    }

    private static string Read(BitmapSource image, CancellationToken token = default) =>
        CaptureOcr.RecognizeAsync(image, token).GetAwaiter().GetResult();

    private static BitmapSource Sample(string text, int width = 620, int height = 92, int size = 40, int top = 15)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            // Keep the large sample's full width so it exercises the engine's dimension limit.
            if (width == 5000) dc.DrawRectangle(Brushes.LightGray, null, new Rect(0, 0, 2, 2));
            var label = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, Brushes.Black, 1);
            dc.DrawText(label, new Point(20, top));
        }
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
