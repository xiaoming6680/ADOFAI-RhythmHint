using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class PreviewEnvelopeTests
{
    [Fact]
    public void BucketsUseBothChannelsAndKeepSilenceWhenReadInChunks()
    {
        var position = 0;
        int Read(float[] data, int offset, int count)
        {
            var samples = Math.Min(count, 26);
            for (var i = 0; i < samples; i += 2, position++)
            {
                data[offset + i] = 0;
                data[offset + i + 1] = position < 128 ? 0 : position < 256 ? -0.25f : 0.5f;
            }
            return samples;
        }

        var result = PreviewEnvelope.Build(192, 2, 2, Read, CancellationToken.None);
        Assert.Equal(384, position);
        Assert.Equal(192, result.Length);
        Assert.All(result.Take(64), x => Assert.Equal(0, x));
        Assert.All(result.Skip(64).Take(64), x => Assert.Equal(0.5f, x, 5));
        Assert.All(result.Skip(128), x => Assert.Equal(1, x));
    }

    [Fact]
    public void PartialReadsNeverLoopAroundOrInventPeaks()
    {
        int calls = 0;
        var peaks = PreviewEnvelope.Build(192, 1, 1, (data, _, count) =>
        {
            if (++calls > 1) return 0;
            data[0] = 1;
            return 1;
        }, CancellationToken.None);
        Assert.Equal(1, peaks[0]);
        Assert.All(peaks.Skip(1), x => Assert.Equal(0, x));
        Assert.Empty(PreviewEnvelope.Build(44100, 2, 10, (_, _, _) => 0, CancellationToken.None));
    }

    [Fact]
    public void ChangingSongCancelsBeforeAnotherBlockIsRead()
    {
        using var cancel = new CancellationTokenSource();
        var reads = 0;
        Assert.Throws<OperationCanceledException>(() => PreviewEnvelope.Build(48000, 2, 10, (_, _, count) =>
        {
            reads++;
            cancel.Cancel();
            return count;
        }, cancel.Token));
        Assert.Equal(1, reads);
    }
}
