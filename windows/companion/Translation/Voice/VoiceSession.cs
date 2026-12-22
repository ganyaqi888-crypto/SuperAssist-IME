using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SuperAssist;

// One recording. The decoder is the only producer. A slow translator must
// never block it, and a late hypothesis must never overwrite a finalized line.
internal sealed class VoiceSession : IAsyncDisposable
{
    internal readonly record struct View(string Text, string Translation, bool Missing);
    readonly record struct Line(int Number, long Offset, string Prefix, string Text);
    readonly object gate = new();
    readonly Queue<Line> ready = new();
    readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    readonly StringBuilder text = new(), translation = new();
    readonly Func<string,CancellationToken,Task<string>> translate;
    readonly VoiceSpeakers? speakers;
    readonly VoiceArchive? archive;
    readonly CancellationTokenSource lifetime;
    readonly Task worker;
    long samples;
    int number;
    bool dirty, missing;
    string live = "", liveTranslation = "";
    Line? preview;

    internal VoiceSession(Func<string,CancellationToken,Task<string>> translate, bool distinguish,
        VoiceArchive? archive, CancellationToken cancel)
    {
        this.translate = translate;
        this.archive = archive;
        speakers = distinguish ? new VoiceSpeakers() : null;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        worker = Task.Run(Pump);
    }

    internal void Audio(float[] block)
    {
        samples += block.Length;
        archive?.Audio(block);
    }

    internal void Preview(string raw)
    {
        string value = VoicePunctuation.Format(raw, false);
        lock (gate)
        {
            live = value;
            dirty = true;
            preview = new(number, samples, "", value);
        }
        wake.Writer.TryWrite(true);
    }

    internal void Commit(string raw, ReadOnlyMemory<float> audio)
    {
        string value = VoicePunctuation.Format(raw, true);
        if (value.Length == 0) return;
        string prefix = speakers == null ? "" : speakers.Identify(audio.Span) is int id
            ? $"说话人 {id}　" : "说话人未知　";
        var line = new Line(number, Math.Max(0, samples - audio.Length), prefix, value);
        archive?.Line(false, line.Offset, prefix + value);
        lock (gate)
        {
            number++;
            text.Append(prefix).AppendLine(value);
            // Keep the last translation visible until the final one arrives.
            live = "";
            preview = null;
            dirty = true;
            // Keep ASR and WAV continuous even if inference stalls for minutes.
            // A gap is reported in both the live view and exported translation.
            if (ready.Count < 32) ready.Enqueue(line);
            else missing = true;
        }
        wake.Writer.TryWrite(true);
    }

    async Task Pump()
    {
        var token = lifetime.Token;
        int next = 0;
        void Publish(long offset, string value)
        {
            archive?.Line(true, offset, value);
            lock (gate)
            {
                translation.AppendLine(value);
                liveTranslation = "";
                dirty = true;
            }
        }
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                Line line;
                bool final;
                lock (gate)
                {
                    final = ready.TryDequeue(out line);
                    if (!final && preview is Line p) { line = p; preview = null; }
                }
                if (!final && line.Text == null)
                {
                    if (!await wake.Reader.WaitToReadAsync(token).ConfigureAwait(false)) break;
                    wake.Reader.TryRead(out _);
                    continue;
                }
                string result;
                try
                {
                    result = await translate(line.Text,token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException();
                    if (final && DraftReview.Check(line.Text,result).Length > 0) result += "〔请核对〕";
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    if (!final) continue;
                    result = "〔本段翻译失败〕";
                    lock (gate) missing = true;
                }
                token.ThrowIfCancellationRequested();
                if (final)
                {
                    if (line.Number > next) Publish(line.Offset, $"〔翻译积压，略过 {line.Number-next} 段〕");
                    Publish(line.Offset, line.Prefix + result);
                    next = line.Number + 1;
                }
                else lock (gate)
                {
                    if (line.Number != number) continue;
                    liveTranslation = result;
                    dirty = true;
                }
            }
            if (number > next) Publish(samples, $"〔翻译积压，略过 {number-next} 段〕");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // The panel polls only changed tails. Avoid copying the entire day's text
    // on every partial or filling the WPF dispatcher while the window is busy.
    internal View? Changed()
    {
        static string Tail(StringBuilder lines, string current)
        {
            int start = Math.Max(0, lines.Length - 2048);
            if (start > 0 && char.IsLowSurrogate(lines[start])) start++;
            return (start > 0 ? "…" : "") + lines.ToString(start, lines.Length-start) + current;
        }
        lock (gate)
        {
            if (!dirty) return null;
            dirty = false;
            return new View(Tail(text,live), Tail(translation,liveTranslation), missing);
        }
    }

    internal View Result()
    {
        lock (gate) return new(text.ToString().TrimEnd(),translation.ToString().TrimEnd(),missing);
    }

    internal async Task Finish()
    {
        wake.Writer.TryComplete();
        await worker.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try { await Finish().ConfigureAwait(false); }
        finally { lifetime.Dispose(); archive?.Dispose(); }
    }
}
