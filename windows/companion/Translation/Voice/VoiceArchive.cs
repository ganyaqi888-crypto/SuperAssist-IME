using System;
using System.IO;
using System.Text;
using NAudio.Wave;

namespace SuperAssist;

// Only created for an explicit recording opt-in. Audio and transcript writes
// run off the microphone callback. A failed archive must not stop dictation.
internal sealed class VoiceArchive : IDisposable
{
    internal static string Home => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperAssist", "Dictation");
    internal readonly string Folder;
    internal volatile bool Failed;
    internal volatile bool Started;
    readonly int partSamples;
    readonly object gate = new();
    readonly byte[] buffer = new byte[8192];
    WaveFileWriter? wave;
    StreamWriter? original, translation;
    int part, written, flushed;
    bool closed;

    internal VoiceArchive(string root, int seconds = 600)
    {
        Folder = Path.Combine(root, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        partSamples = checked(seconds * LocalDictation.Rate);
        if (seconds <= 0 || seconds > 3600) throw new ArgumentOutOfRangeException(nameof(seconds));
    }

    static StreamWriter CreateText(string file) => new(
        new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
        new UTF8Encoding(false)) { AutoFlush = true };

    void OpenPart()
    {
        Directory.CreateDirectory(Folder);
        if (new DriveInfo(Path.GetPathRoot(Folder)!).AvailableFreeSpace < 256L * 1024 * 1024 + 2L * partSamples)
            throw new IOException("录音磁盘空间不足。");
        var file = new FileStream(Path.Combine(Folder, $"{++part:0000}.wav"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try { wave = new WaveFileWriter(file, new WaveFormat(LocalDictation.Rate, 16, 1)); }
        catch { file.Dispose(); throw; }
        written = flushed = 0;
        Started = true;
    }

    internal void Audio(ReadOnlySpan<float> block)
    {
        lock (gate)
        {
            if (closed) return;
            try
            {
                while (!block.IsEmpty)
                {
                    if (wave == null) OpenPart();
                    int count = Math.Min(Math.Min(buffer.Length / 2, partSamples - written), block.Length);
                    for (int i = 0; i < count; i++)
                    {
                        short sample = (short)Math.Clamp(block[i] * 32768f, short.MinValue, short.MaxValue);
                        buffer[2*i] = (byte)sample;
                        buffer[2*i+1] = (byte)(sample >> 8);
                    }
                    wave!.Write(buffer, 0, count * 2);
                    written += count;
                    block = block[count..];
                    if (written == partSamples)
                    {
                        wave.Dispose();
                        wave = null;
                    }
                    else if (written - flushed >= LocalDictation.Rate)
                    {
                        // Refresh the RIFF header even if the app exits mid-part.
                        wave.Flush();
                        flushed = written;
                    }
                }
            }
            catch (Exception e) when (StorageError(e)) { Failed = true; Dispose(); }
        }
    }

    internal void Line(bool translated, long samples, string text)
    {
        lock (gate)
        {
            if (closed) return;
            try
            {
                var writer = translated
                    ? translation ??= CreateText(Path.Combine(Folder, "译文.txt"))
                    : original ??= CreateText(Path.Combine(Folder, "原文.txt"));
                long seconds = samples / LocalDictation.Rate;
                writer.WriteLine($"[{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}] {text}");
            }
            catch (Exception e) when (StorageError(e)) { Failed = true; Dispose(); }
        }
    }

    static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException
        or ArgumentException or System.Security.SecurityException;

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            foreach (IDisposable? item in new IDisposable?[] {wave, original, translation})
                try { item?.Dispose(); }
                catch (Exception e) when (StorageError(e)) { Failed = true; }
        }
    }
}
