using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;

namespace SuperAssist;

internal sealed class LocalOcr : IDisposable
{
    private readonly InferenceSession detector, reader;
    private readonly string[] alphabet;
    private const int MaxBoxes = 256;

    public LocalOcr(string directory)
    {
        string FileName(string name, string sha)
        {
            string file = Path.Combine(directory, name);
            using var stream = File.OpenRead(file);
            if (Convert.ToHexString(SHA256.HashData(stream)) != sha)
                throw new InvalidDataException("识字模型校验失败，请检查安装包。");
            return file;
        }
        alphabet = File.ReadAllLines(FileName("characters.txt",
            "D1979E9F794C464C0D2E0B70A7FE14DD978E9DC644C0E71F14158CDF8342AF1B"));
        using var options = new SessionOptions
        {
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 3),
            InterOpNumThreads = 1,
            EnableMemoryPattern = false,
            EnableCpuMemArena = false
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        detector = new InferenceSession(FileName("det.onnx",
            "4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE"), options);
        try
        {
            reader = new InferenceSession(FileName("rec.onnx",
                "5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5"), options);
        }
        catch { detector.Dispose(); throw; }
    }

    internal static void CheckSize(BitmapSource image) => CheckSize(image.PixelWidth, image.PixelHeight);

    internal static void CheckSize(int width, int height)
    {
        if (height < 3 || width < 3 || (long)width * height > 24000000 ||
            Math.Max(width, height) > 12000)
            throw new InvalidDataException("图片过小或过大，请裁剪后重试。");
    }

    public string Read(BitmapSource image, CancellationToken stop)
    {
        CheckSize(image);
        int w = image.PixelWidth, h = image.PixelHeight;
        double scale = Math.Min(2.0, 1536.0 / Math.Max(w, h));
        int Grid(int side) => 32 * Math.Max(1, (int)Math.Round(scale * side / 32));
        stop.ThrowIfCancellationRequested();
        var prob = Infer(detector, image, Grid(w), Grid(h), true);
        var boxes = FindRegions(prob, Grid(w), Grid(h), w, h, stop);
        if (boxes.Count == 0) return "";
        var result = new StringBuilder();
        int rowBottom = -1;
        foreach (var box in boxes)
        {
            stop.ThrowIfCancellationRequested();
            var crop = new CroppedBitmap(image, box);
            int width = Math.Clamp((int)Math.Ceiling(box.Width * 48.0 / box.Height), 16, 2048);
            var scores = Infer(reader, crop, width, 48, false);
            string text = Decode(scores);
            if (text.Length == 0) continue;
            if (result.Length > 0) result.Append(box.Y + box.Height / 2 < rowBottom ? " " : Environment.NewLine);
            result.Append(text);
            rowBottom = box.Y + box.Height;
        }
        return result.ToString();
    }

    // PP-OCRv5 expects BGR planar input. Flatten transparent bitmap pixels on white.
    private static float[] Infer(InferenceSession model, BitmapSource image, int width, int height, bool detect)
    {
        var scaled = new TransformedBitmap(image,
            new ScaleTransform((double)width / image.PixelWidth, (double)height / image.PixelHeight));
        var pixels = new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);
        if (pixels.PixelWidth != width || pixels.PixelHeight != height)
            throw new InvalidDataException("无法缩放图片。");
        int plane = width * height;
        byte[] bytes = new byte[plane * 4];
        pixels.CopyPixels(bytes, width * 4, 0);
        var input = new float[plane * 3];
        ReadOnlySpan<float> mean = [0.485f, 0.456f, 0.406f], std = [0.229f, 0.224f, 0.225f];
        for (int c = 0; c < 3; ++c)
        {
            float bias = detect ? mean[c] : 0.5f;
            float factor = detect ? std[c] : 0.5f;
            for (int p = 0; p < plane; p++)
                input[c * plane + p] = ((bytes[4 * p + c] + 255 - bytes[4 * p + 3]) / 255f - bias) / factor;
        }
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, [1L, 3, height, width]);
        using var options = new RunOptions();
        using var response = model.Run(options,
            new Dictionary<string, OrtValue> { [model.InputMetadata.Keys.Single()] = tensor },
            model.OutputMetadata.Keys.ToArray());
        return response.Single().GetTensorDataAsSpan<float>().ToArray();
    }

    // Threshold the probability map and expand connected text kernels to complete lines.
    private static List<Int32Rect> FindRegions(float[] map, int w, int h, int originalW, int originalH,
        CancellationToken stop)
    {
        if (map.Length != w * h) throw new InvalidDataException("检测模型输出不匹配。");
        var regions = new List<Int32Rect>();
        var queue = new Queue<int>();
        void Enqueue(int i)
        {
            if (map[i] < .3f || !float.IsFinite(map[i])) return;
            map[i] = -map[i];
            queue.Enqueue(i);
        }

        for (int i = 0; i < map.Length; ++i)
        {
            if (map[i] < .3f) continue;
            stop.ThrowIfCancellationRequested();
            int x1 = w, x2 = -1, y1 = h, y2 = -1, count = 0;
            double sum = 0;
            Enqueue(i);
            while (queue.TryDequeue(out int pixel))
            {
                int x = pixel % w, y = pixel / w;
                x1 = Math.Min(x1, x); x2 = Math.Max(x2, x);
                y1 = Math.Min(y1, y); y2 = Math.Max(y2, y);
                ++count;
                sum -= map[pixel];
                if (x > 0) Enqueue(pixel - 1);
                if (x + 1 < w) Enqueue(pixel + 1);
                if (y > 0) Enqueue(pixel - w);
                if (y + 1 < h) Enqueue(pixel + w);
            }
            if (count < 12 || sum < .5 * count || y2 - y1 < 2 || x2 - x1 < 2) continue;
            int pad = Math.Max(2, (int)Math.Round(.55 * (y2 - y1 + 1)));
            int left = Math.Max(0, (x1 - pad) * originalW / w);
            int top = Math.Max(0, (y1 - pad) * originalH / h);
            int right = Math.Min(originalW, ((x2 + 1 + pad) * originalW + w - 1) / w);
            int bottom = Math.Min(originalH, ((y2 + 1 + pad) * originalH + h - 1) / h);
            if (right - left < 3 || bottom - top < 3) continue;
            regions.Add(new Int32Rect(left, top, right - left, bottom - top));
            if (regions.Count > MaxBoxes) throw new InvalidDataException("检测到太多文字区域，请分块识别。");
        }

        // Align fragments (e.g. invoice columns) using centre baselines before ordering.
        var sorted = new List<Int32Rect>();
        while (regions.Count > 0)
        {
            int anchor = regions.Min(b => b.Y + b.Height / 2);
            var line = regions.Where(b => b.Y + b.Height / 2 - anchor < b.Height * .45)
                .OrderBy(b => b.X).ToArray();
            foreach (var box in line)
            {
                regions.Remove(box);
                sorted.Add(box);
            }
        }
        return sorted;
    }

    private string Decode(ReadOnlySpan<float> scores)
    {
        int size = alphabet.Length + 2;
        if (scores.Length % size != 0) throw new InvalidDataException("模型与字符表不匹配。");
        var text = new StringBuilder();
        int previous = 0, count = 0;
        double confidence = 0;
        for (int i = 0; i < scores.Length; i += size)
        {
            var step = scores.Slice(i, size);
            int index = 0;
            for (int j = 1; j < size; ++j)
                if (step[j] > step[index]) index = j;
            if (index > 0 && previous != index)
            {
                text.Append(index <= alphabet.Length ? alphabet[index - 1] : " ");
                ++count;
                confidence += step[index];
            }
            previous = index;
        }
        return confidence >= count * .45 ? text.ToString().Trim() : "";
    }

    public void Dispose()
    {
        reader.Dispose();
        detector.Dispose();
    }
}
