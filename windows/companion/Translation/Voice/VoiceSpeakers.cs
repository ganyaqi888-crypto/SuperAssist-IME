using System;

namespace SuperAssist;

// One instance per recording, called serially on completed speech segments.
// These are anonymous acoustic groups. Similar voices may merge and a large
// change in delivery may split a speaker. Never persist the audio or profiles.
internal sealed class VoiceSpeakers
{
    private const int Frame = 640; // 40 ms of mono 16 kHz PCM
    private const int MaxFrames = 256;
    private readonly (double Pitch, double Tilt)[] groups = new (double, double)[6];
    private int count;

    internal int? Identify(ReadOnlySpan<float> samples)
    {
        if (samples.Length < Frame * 8) return null;
        Span<double> pitch = stackalloc double[MaxFrames];
        Span<double> tilt = stackalloc double[MaxFrames];
        int voiced = 0;
        int step = Math.Max(Frame, 1 + (samples.Length - 1) / MaxFrames);
        int frames = 1 + (samples.Length - Frame) / step;
        for (int i = 0; i < frames; i++)
        {
            if (Measure(samples.Slice(i * step, Frame), out pitch[voiced], out tilt[voiced]))
                voiced++;
        }
        if (voiced < 8) return null;
        pitch[..voiced].Sort();
        tilt[..voiced].Sort();
        // Reject widely separated pitches within one segment, e.g. a turn
        // change without a pause. A single label cannot describe both voices.
        if (pitch[voiced * 3 / 4] - pitch[voiced / 4] > 8) return null;
        double p = pitch[voiced / 2], t = tilt[voiced / 2];

        int nearest = -1;
        double best = double.PositiveInfinity, second = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            double dp = (p - groups[i].Pitch) / 3.5; // semitones
            double dt = (t - groups[i].Tilt) / 3;    // dB
            double distance = Math.Sqrt(dp * dp + dt * dt);
            if (distance < best)
            {
                second = best;
                best = distance;
                nearest = i;
            }
            else second = Math.Min(second, distance);
        }
        // Leave a gap between matching and creating a group. Ambiguous or
        // short observations must not move a centroid or consume a new ID.
        if (best <= 1)
        {
            if (second - best < 0.3) return null;
            var g = groups[nearest];
            if (voiced >= 12 && best < 0.7)
                groups[nearest] = (g.Pitch + (p - g.Pitch) / 8, g.Tilt + (t - g.Tilt) / 8);
            return nearest + 1;
        }
        if (best < 1.6 || voiced < 12 || count == groups.Length) return null;
        groups[count] = (p, t);
        return ++count;
    }

    private static bool Measure(ReadOnlySpan<float> frame, out double pitch, out double tilt)
    {
        pitch = tilt = 0;
        Span<double> x = stackalloc double[Frame / 2];
        double mean = 0;
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = (frame[2 * i] + frame[2 * i + 1]) * 0.5;
            mean += x[i];
        }
        mean /= x.Length;
        double energy = 0, difference = 0;
        for (int i = 0; i < x.Length; i++)
        {
            x[i] -= mean;
            energy += x[i] * x[i];
            if (i == 0) continue;
            double delta = x[i] - x[i - 1];
            difference += delta * delta;
        }
        if (!double.IsFinite(energy) || energy < x.Length * 0.004 * 0.004 || difference == 0)
            return false;

        // Normalized autocorrelation at 8 kHz. Prefer the first strong local
        // peak to avoid selecting a multiple of the fundamental period.
        const int minLag = 21, maxLag = 114; // approximately 70-380 Hz
        Span<double> scores = stackalloc double[maxLag + 2];
        double best = 0;
        for (int lag = minLag - 1; lag <= maxLag + 1; lag++)
        {
            double a = 0, b = 0, cross = 0;
            for (int i = lag; i < x.Length; i++)
            {
                double u = x[i], v = x[i - lag];
                cross += u * v;
                a += u * u;
                b += v * v;
            }
            scores[lag] = a * b > 0 ? cross / Math.Sqrt(a * b) : 0;
            best = Math.Max(best, scores[lag]);
        }
        if (best < 0.65) return false;
        for (int lag = minLag; lag <= maxLag; lag++)
        {
            if (scores[lag] < best * 0.9 || scores[lag] < scores[lag - 1] || scores[lag] < scores[lag + 1])
                continue;
            pitch = 12 * Math.Log2(8000.0 / lag);
            tilt = 10 * Math.Log10(difference / energy);
            return true;
        }
        return false;
    }
}
