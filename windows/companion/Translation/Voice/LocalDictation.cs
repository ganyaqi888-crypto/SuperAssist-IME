using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NAudio.Wave;
using SherpaOnnx;

namespace SuperAssist;

internal sealed class LocalDictation : IDisposable
{
    private const int Rate = 16000;
    private readonly OnlineRecognizer recognizer;

    private static string Model(string directory, string name, string expected)
    {
        var path = Path.Combine(directory, name);
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != expected)
            throw new InvalidDataException("语音模型校验失败，请检查安装包。");
        return path;
    }

    public LocalDictation(string directory)
    {
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = Rate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.NumThreads = 2;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Tokens = Model(directory, "tokens.txt",
            "59ABA8873A2ED1E122C25FEE421E25F283B63290EFBDE85C1F01A853D83CB6E6");
        config.ModelConfig.Paraformer.Encoder = Model(directory, "encoder.int8.onnx",
            "81A70226A8934E6ED92AA1D4FC486B428B5398E2F2619ED4897B7294CAB90E9A");
        config.ModelConfig.Paraformer.Decoder = Model(directory, "decoder.int8.onnx",
            "F3CCA9F77BB9D93C8FCBFB63AE617B6B1EE96818DF3AA3B151C40658FE38594F");
        config.DecodingMethod = "greedy_search";
        config.EnableEndpoint = 1;
        config.Rule1MinTrailingSilence = 3f;
        config.Rule2MinTrailingSilence = 1.4f;
        config.Rule3MinUtteranceLength = 30f;
        recognizer = new OnlineRecognizer(config);
    }

    internal static float[] ConvertPcm(byte[] pcm, int size)
    {
        var samples = new float[size / 2];
        for (int i = 0; i < samples.Length; ++i)
            samples[i] = BitConverter.ToInt16(pcm, 2 * i) / 32768f;
        return samples;
    }

    // Consume a bounded queue on a background worker. No audio or transcript is written to disk.
    internal async Task<string> Decode(ChannelReader<float[]> samples, IProgress<string> partial, CancellationToken cancel)
    {
        using var stream = recognizer.CreateStream();
        var complete = new StringBuilder();
        string previous = "";
        void Process()
        {
            while (recognizer.IsReady(stream))
            {
                cancel.ThrowIfCancellationRequested();
                recognizer.Decode(stream);
            }
        }

        await foreach (var block in samples.ReadAllAsync(cancel).ConfigureAwait(false))
        {
            cancel.ThrowIfCancellationRequested();
            stream.AcceptWaveform(Rate, block);
            Process();
            var sentence = recognizer.GetResult(stream).Text.Trim();
            if (sentence.Length != 0 && sentence != previous)
            {
                previous = sentence;
                partial.Report(complete.ToString() + sentence);
            }
            if (recognizer.IsEndpoint(stream))
            {
                if (sentence.Length != 0) complete.AppendLine(sentence);
                recognizer.Reset(stream);
                previous = "";
            }
        }
        stream.AcceptWaveform(Rate, new float[Rate / 2]);
        stream.InputFinished();
        Process();
        return complete.Append(recognizer.GetResult(stream).Text.Trim()).ToString().Trim();
    }

    public async Task<string> Record(int device, IProgress<string> partial, Action started, CancellationToken stop, CancellationToken cancel)
    {
        var samples = Channel.CreateBounded<float[]>(new BoundedChannelOptions(64) { SingleReader = true });
        using var input = new WaveInEvent { DeviceNumber = device, WaveFormat = new WaveFormat(Rate, 16, 1),
            BufferMilliseconds = 100, NumberOfBuffers = 4 };
        input.DataAvailable += (_, e) =>
        {
            if (!samples.Writer.TryWrite(ConvertPcm(e.Buffer, e.BytesRecorded)))
                samples.Writer.TryComplete(new InvalidDataException("录音处理不及，已停止。请关闭占用较高的程序后重试。"));
        };
        input.RecordingStopped += (_, e) => samples.Writer.TryComplete(e.Exception);
        cancel.ThrowIfCancellationRequested();
        stop.ThrowIfCancellationRequested();
        input.StartRecording();
        try
        {
            started();
            using var finish = stop.Register(() =>
            {
                try { input.StopRecording(); }
                catch (Exception error) { samples.Writer.TryComplete(error); }
            });
            return await Decode(samples.Reader, partial, cancel).ConfigureAwait(false);
        }
        finally
        {
            try { input.StopRecording(); } catch { }
        }
    }

    public void Dispose() => recognizer.Dispose();
}
