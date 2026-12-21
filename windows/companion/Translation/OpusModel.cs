using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.ML.OnnxRuntime;

namespace SuperAssist;

// CPU only. Keep the inference sessions outside the TSF host and lazily load one pair.
internal sealed class OpusModel : IDisposable
{
    private readonly string[] pieces;
    private readonly Dictionary<string, (int Id, double Weight)> vocabulary = new(StringComparer.Ordinal);
    private readonly int longest;
    private readonly InferenceSession encoder;
    private readonly InferenceSession decoder;
    private readonly int startId;
    private static readonly string[] EncoderOutput = { "last_hidden_state" };
    private static readonly string[] DecoderOutput = { "logits" };

    public OpusModel(string folder)
    {
        using var config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "config.json")));
        startId = config.RootElement.GetProperty("decoder_start_token_id").GetInt32();
        using var tokens = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "tokenizer.json")));
        var rows = tokens.RootElement.GetProperty("model").GetProperty("vocab");
        pieces = new string[rows.GetArrayLength()];
        int index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var word = row[0].GetString()!;
            pieces[index] = word;
            // The exported joint vocabulary uses -100 for unreachable pieces.
            var weight = row[1].GetDouble();
            if (index > 1 && index != startId && weight > -100)
            {
                vocabulary[word] = (index, weight);
                longest = Math.Max(longest, word.Length);
            }
            ++index;
        }
        if (pieces.Length != 65001 || pieces[0] != "</s>" || pieces[1] != "<unk>" || startId != 65000)
            throw new InvalidDataException("不支持这份模型的词表。");

        using var options = new SessionOptions
        {
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 3),
            InterOpNumThreads = 1,
            EnableMemoryPattern = false,
            EnableCpuMemArena = false
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        encoder = new InferenceSession(Path.Combine(folder, "encoder_model_quantized.onnx"), options);
        try { decoder = new InferenceSession(Path.Combine(folder, "decoder_model_quantized.onnx"), options); }
        catch { encoder.Dispose(); throw; }
    }

    // Viterbi over the Unigram vocabulary. Uncovered characters are never silently discarded.
    private long[] Encode(string text)
    {
        var input = "▁" + Regex.Replace(text.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", "▁");
        var best = new double[input.Length + 1];
        Array.Fill(best, double.NegativeInfinity);
        best[0] = 0;
        var path = new (int Offset, int Piece)[best.Length];
        var lexicon = vocabulary.GetAlternateLookup<ReadOnlySpan<char>>();
        for (int i = 0; i < input.Length; ++i)
        {
            if (double.IsNegativeInfinity(best[i])) continue;
            for (int j = i + 1; j <= Math.Min(input.Length, i + longest); ++j)
            {
                if (!lexicon.TryGetValue(input.AsSpan(i, j - i), out var token)) continue;
                if (best[i] + token.Weight <= best[j]) continue;
                best[j] = best[i] + token.Weight;
                path[j] = (i, token.Id);
            }
        }
        if (!double.IsFinite(best[^1])) throw new InvalidDataException("含离线模型不认识的字符，请检查原文。");
        var result = new List<long> { 0 };
        for (int j = input.Length; j > 0; j = path[j].Offset) result.Add(path[j].Piece);
        result.Reverse();
        return result.ToArray();
    }

    public string Translate(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var input = Encode(text);
        using var options = new RunOptions();
        using var ids = OrtValue.CreateTensorValueFromMemory(input, new long[] { 1, input.Length });
        using var mask = OrtValue.CreateTensorValueFromMemory(Enumerable.Repeat(1L, input.Length).ToArray(), new long[] { 1, input.Length });
        using var encoded = encoder.Run(options, new Dictionary<string, OrtValue>
            { ["input_ids"] = ids, ["attention_mask"] = mask }, EncoderOutput);
        var inputs = new Dictionary<string, OrtValue>
            { ["encoder_hidden_states"] = encoded.First(), ["encoder_attention_mask"] = mask };
        int limit = Math.Clamp(4 * input.Length + 12, 28, 160);
        var generated = new long[limit + 1];
        generated[0] = startId;
        var output = new StringBuilder();
        for (int step = 1; step <= limit; ++step)
        {
            token.ThrowIfCancellationRequested();
            using var prefix = OrtValue.CreateTensorValueFromMemory<long>(generated[..step], new long[] { 1, step });
            inputs["input_ids"] = prefix;
            using var outputs = decoder.Run(options, inputs, DecoderOutput);
            var scores = outputs.First().GetTensorDataAsSpan<float>()[^pieces.Length..];
            int winner = 0;
            for (int j = 1; j < startId; ++j)
                if (scores[j] > scores[winner]) winner = j;
            if (winner == 0 && output.Length != 0)
                return output.ToString().Replace('▁', ' ').Trim();
            if (winner <= 1) throw new InvalidDataException("离线模型无法完整翻译，请核对原文。");
            output.Append(pieces[winner]);
            generated[step] = winner;
            // Stop a degenerate decoding loop instead of burning the entire budget.
            for (int width = 1; width <= 8 && width * 4 <= step; ++width)
            {
                if (generated.AsSpan(step + 1 - 4 * width, 3 * width)
                    .SequenceEqual(generated.AsSpan(step + 1 - 3 * width, 3 * width)))
                    throw new InvalidDataException("译文异常重复，请改用较短句子或整句校译。");
            }
        }
        throw new InvalidDataException("译文未完成，建议分段翻译。");
    }

    public void Dispose()
    {
        decoder.Dispose();
        encoder.Dispose();
    }
}
