using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RectangleF = System.Drawing.RectangleF;

namespace SuperAssist;

// Use the Windows SDK ABI so the offline net9.0-windows build needs no WinRT projection package.
internal static class CaptureOcr
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const string NoLanguage = "未找到可用的 OCR 语言包，请在 Windows 语言设置中添加简体中文或英语的光学字符识别功能。";

    internal static async Task<string> RecognizeAsync(BitmapSource image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!image.IsFrozen || image.PixelWidth < 8 || image.PixelHeight < 8)
            throw new InvalidOperationException("截图区域过小或尚未就绪，请重新框选完整文字。");

        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Recognize(image, token), token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or InvalidOperationException))
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"Windows 文字识别不可用，请检查 OCR 语言包或缩小选区后重试（0x{e.HResult:X8}）。", e);
        }
        finally { Gate.Release(); }
    }

    private static string Recognize(BitmapSource image, CancellationToken token)
    {
        // Keep initialization, calls and cleanup on the same MTA worker.
        Check(RoInitialize(1));
        try
        {
            using var factory = Com.Factory("Windows.Media.Ocr.OcrEngine", "5bffa85a-3384-3540-9940-699120d428a8");
            int limit = Math.Min(4096, factory.Number(6)); // MaxImageDimension
            image = TrimMargins(image);
            int longest = Math.Max(image.PixelWidth, image.PixelHeight);
            double scale = Math.Min(longest <= 1500 ? 2.0 : 1.0, (double)limit / longest);
            if (Math.Min(image.PixelWidth, image.PixelHeight) * scale < 8)
                throw new InvalidOperationException("选区过长，请分段框选文字。");
            if (scale != 1.0)
                image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            token.ThrowIfCancellationRequested();
            using var bitmap = CreateBitmap(image);
            using var languages = Com.Factory("Windows.Globalization.Language", "9b0252ac-0c27-44f8-b792-9793fb66c63e");
            string? preferred = null;
            foreach (string tag in new[] { "zh-Hans-CN", "en-US", "" })
            {
                // Only use the profile fallback if neither requested language is installed.
                if (tag.Length == 0 && preferred != null) break;
                token.ThrowIfCancellationRequested();
                using var engine = CreateEngine(factory, languages, tag);
                if (engine == null) continue;
                bool chinese = tag == "zh-Hans-CN";
                string text = ReadText(engine, bitmap, chinese, token);
                if (text.Length > 0 && (!chinese || ContainsHan(text))) return text;
                preferred ??= text;
            }
            if (preferred == null) throw new InvalidOperationException(NoLanguage);
            if (preferred.Length == 0)
                throw new InvalidOperationException("没有识别到文字，请框选清晰文字并检查对应的 OCR 语言包。");
            return preferred;
        }
        finally { RoUninitialize(); }
    }

    // Very wide selections with a short label can produce empty results. Trim uniform
    // margins before scaling, keeping a small border and bounding the analysis cost.
    private static BitmapSource TrimMargins(BitmapSource image)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        if ((long)width * height > 4_000_000 || width < 180 || height < 20) return image;
        var pixels = new byte[width * height];
        new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0).CopyPixels(pixels, width, 0);
        byte background = pixels[0];
        int left = width, top = height, right = 0, bottom = 0;
        for (int y = 0; y < height; y++)
        {
            var row = pixels.AsSpan(y * width, width);
            int start = row.IndexOfAnyExcept(background);
            if (start < 0) continue;
            left = Math.Min(left, start);
            top = Math.Min(top, y);
            right = Math.Max(right, row.LastIndexOfAnyExcept(background) + 1);
            bottom = y + 1;
        }
        if (left >= right || (right - left > width * 0.6 && bottom - top > height * 0.6)) return image;
        const int margin = 14;
        left = Math.Max(0, left - margin);
        top = Math.Max(0, top - margin);
        right = Math.Min(width, right + margin);
        bottom = Math.Min(height, bottom + margin);
        return new CroppedBitmap(image, new Int32Rect(left, top, right - left, bottom - top));
    }

    private static Com? CreateEngine(Com factory, Com languages, string tag)
    {
        nint engine;
        if (tag.Length == 0)
        {
            Check(factory.Method<ReadPtr>(10)(factory.Ptr, out engine)); // TryCreateFromUserProfileLanguages
        }
        else
        {
            using var name = new HString(tag);
            Check(languages.Method<FromPtr>(6)(languages.Ptr, name.Ptr, out var value));
            using var language = new Com(value);
            Check(factory.Method<FromPtr>(9)(factory.Ptr, language.Ptr, out engine)); // TryCreateFromLanguage
        }
        return engine == 0 ? null : new Com(engine);
    }

    private static Com CreateBitmap(BitmapSource source)
    {
        // Copy from WPF directly into a temporary WinRT IBuffer. No image files.
        int width = source.PixelWidth, height = source.PixelHeight;
        int length = checked(width * height);
        using var buffers = Com.Factory("Windows.Storage.Streams.Buffer", "71af914d-c10f-484b-bc50-14bc623b3a27");
        Check(buffers.Method<FromInt>(6)(buffers.Ptr, length, out var value));
        using var buffer = new Com(value);
        Check(buffer.Method<WriteInt>(8)(buffer.Ptr, length)); // IBuffer.Length
        using var access = buffer.Query("905a0fef-bc53-11df-8c49-001e4fc686da"); // IBufferByteAccess
        Check(access.Method<ReadPtr>(3)(access.Ptr, out var bytes));
        var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
        gray.CopyPixels(Int32Rect.Empty, bytes, length, width);

        using var bitmaps = Com.Factory("Windows.Graphics.Imaging.SoftwareBitmap", "df0385db-672f-4a9d-806e-c2442f343e86");
        const int Gray8 = 62;
        Check(bitmaps.Method<CopyBitmap>(9)(bitmaps.Ptr, buffer.Ptr, Gray8, width, height, out var bitmap));
        return new Com(bitmap);
    }

    private static string ReadText(Com engine, Com bitmap, bool chinese, CancellationToken token)
    {
        Check(engine.Method<FromPtr>(6)(engine.Ptr, bitmap.Ptr, out var pending)); // RecognizeAsync
        using var operation = new Com(pending);
        using var info = operation.Query("00000036-0000-0000-c000-000000000046"); // IAsyncInfo
        var start = Stopwatch.GetTimestamp();
        while (info.Number(7) == 0) // AsyncStatus.Started
        {
            if (token.IsCancellationRequested || Stopwatch.GetElapsedTime(start).TotalSeconds > 30)
            {
                _ = info.Method<Command>(9)(info.Ptr); // Cancel, then release our references
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("文字识别超时，请缩小选区后重试。");
            }
            Thread.Sleep(12);
        }
        token.ThrowIfCancellationRequested();
        using var result = operation.Object(8); // IAsyncOperation<OcrResult>.GetResults
        using var lines = result.Object(6); // OcrResult.Lines
        var text = new StringBuilder();
        int count = lines.Number(7);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var line = lines.At(i);
            string row = chinese ? JoinWords(line) : line.Text();
            if (row.Length == 0) continue;
            if (text.Length > 0) text.AppendLine();
            text.Append(row);
        }
        return text.ToString();
    }

    // The Chinese recognizer can split even a single Latin word into several tokens.
    // Use their actual pixel gap to retain spaces between words, not within one word.
    private static string JoinWords(Com line)
    {
        using var words = line.Object(6); // OcrLine.Words
        var row = new StringBuilder();
        RectangleF previous = default;
        int count = words.Number(7);
        for (int i = 0; i < count; i++)
        {
            using var word = words.At(i);
            string next = word.Text();
            if (next.Length == 0) continue;
            Check(word.Method<ReadRect>(6)(word.Ptr, out var bounds)); // OcrWord.BoundingRect
            if (row.Length > 0 && bounds.Left - previous.Right > 0.20f * Math.Max(previous.Height, bounds.Height))
                row.Append(' ');
            row.Append(next);
            previous = bounds;
        }
        return row.ToString();
    }

    private static bool ContainsHan(string text) => text.AsSpan().IndexOfAnyInRange('\u3400', '\u9fff') >= 0;

    // Slot positions follow the SDK's winrt headers (IInspectable slots 0–5, IUnknown slots 0–2).
    // Each Com owns exactly one reference, including QueryInterface results. Never close a bitmap
    // still held by a canceled native operation; release our reference and let WinRT finish with it.
    private sealed class Com(nint value) : IDisposable
    {
        public nint Ptr { get; } = value != 0 ? value : throw new COMException();
        public T Method<T>(int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Ptr), slot * IntPtr.Size));

        public static Com Factory(string name, string id)
        {
            using var text = new HString(name);
            Check(RoGetActivationFactory(text.Ptr, new Guid(id), out var ptr));
            return new Com(ptr);
        }

        public Com Query(string id)
        {
            var iid = new Guid(id);
            Check(Marshal.QueryInterface(Ptr, in iid, out var ptr));
            return new Com(ptr);
        }

        public int Number(int slot)
        {
            Check(Method<ReadInt>(slot)(Ptr, out int number));
            return number;
        }

        public Com Object(int slot)
        {
            Check(Method<ReadPtr>(slot)(Ptr, out var ptr));
            return new Com(ptr);
        }

        public Com At(int index)
        {
            Check(Method<FromInt>(6)(Ptr, index, out var ptr)); // IVectorView<T>.GetAt
            return new Com(ptr);
        }

        public string Text()
        {
            Check(Method<ReadPtr>(7)(Ptr, out var raw)); // OcrLine.Text and OcrWord.Text
            using var text = new HString(raw);
            return text.ToString().Trim();
        }

        public void Dispose() => Marshal.Release(Ptr);
    }

    private sealed class HString(nint value) : IDisposable
    {
        public nint Ptr { get; } = value;
        public HString(string text) : this(Create(text)) { }

        private static nint Create(string text)
        {
            Check(WindowsCreateString(text, text.Length, out var ptr));
            return ptr;
        }

        public override string ToString()
        {
            nint raw = WindowsGetStringRawBuffer(Ptr, out int length);
            return length == 0 ? "" : Marshal.PtrToStringUni(raw, length) ?? "";
        }

        public void Dispose() => WindowsDeleteString(Ptr);
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    private delegate int Command(nint self);
    private delegate int ReadRect(nint self, out RectangleF value);
    private delegate int ReadInt(nint self, out int value);
    private delegate int WriteInt(nint self, int value);
    private delegate int ReadPtr(nint self, out nint value);
    private delegate int FromPtr(nint self, nint arg, out nint value);
    private delegate int FromInt(nint self, int arg, out nint value);
    private delegate int CopyBitmap(nint self, nint buffer, int format, int width, int height, out nint value);

    [DllImport("combase.dll")] private static extern int RoInitialize(int type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid id, out nint ptr);
    [DllImport("combase.dll")] private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, int length, out nint value);
    [DllImport("combase.dll")] private static extern nint WindowsGetStringRawBuffer(nint value, out int length);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
}
