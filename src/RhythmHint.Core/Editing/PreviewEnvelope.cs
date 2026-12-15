using System;
using System.Threading;

namespace RhythmHint.Core;

/// <summary>按试听区间均分音频帧，每格取全部声道的均方根，再按整段最大值归一化。</summary>
public static class PreviewEnvelope
{
    public const int Bars = 192;

    public static float[] Build(int rate, int channels, double seconds, Func<float[], int, int, int> read, CancellationToken token)
    {
        if (rate <= 0 || channels < 1 || channels > 8 || !(seconds > 0) || double.IsInfinity(seconds)) return Array.Empty<float>();
        var frames = Math.Max(1L, (long)Math.Round(rate * seconds));
        var samples = new float[4096 * channels];
        var energy = new double[Bars];
        var counts = new int[Bars];
        long frame = 0;
        while (frame < frames)
        {
            token.ThrowIfCancellationRequested();
            var request = (int)Math.Min(4096, frames - frame) * channels;
            var n = read(samples, 0, request);
            if (n <= 0) break;
            if (n > request || n % channels != 0) throw new ArgumentException(nameof(read));
            for (var i = 0; i < n; i += channels, frame++)
            {
                int bin = (int)(frame * Bars / frames);
                for (var c = 0; c < channels; c++)
                {
                    var sample = samples[i + c];
                    if (float.IsNaN(sample) || float.IsInfinity(sample)) continue;
                    energy[bin] += (double)sample * sample;
                    counts[bin]++;
                }
            }
        }

        if (frame == 0) return Array.Empty<float>();
        var result = new float[Bars];
        float max = 0;
        for (var i = 0; i < Bars; i++)
        {
            result[i] = (float)Math.Sqrt(energy[i] / Math.Max(1, counts[i]));
            max = Math.Max(max, result[i]);
        }
        if (max > 0)
            for (var i = 0; i < Bars; i++) result[i] /= max;
        return result;
    }
}
