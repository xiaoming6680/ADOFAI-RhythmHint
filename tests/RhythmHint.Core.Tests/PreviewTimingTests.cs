using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class PreviewTimingTests
{
    [Fact]
    public void ZeroIsARealStartAndMissingFallsBack()
    {
        var first = LevelHeader.Parse("""{"settings":{"previewSongStart":0,"previewSongDuration":10}}""")!;
        var missing = LevelHeader.Parse("""{"settings":{}}""")!;
        Assert.True(first.HasPreviewStart);
        Assert.False(missing.HasPreviewStart);
        var span = PreviewTiming.Resolve(90, first.PreviewStart, first.PreviewDuration);
        Assert.Equal(new PreviewTiming(0, 10), span);
        Assert.Equal(3.2, span.TimeAt(.32));
        Assert.Equal(new PreviewTiming(30, 15), PreviewTiming.Resolve(90, null, 0));
        Assert.Equal(new PreviewTiming(30, 15), PreviewTiming.Resolve(90, 90, -1));
    }

    [Fact]
    public void PreviewCannotOverrunTheAudioEvenIfTheRemainingClipIsShort()
    {
        var span = PreviewTiming.Resolve(120, 119.5, 10);
        Assert.Equal(new PreviewTiming(119.5, 0.5), span);
        Assert.Equal(119.5, span.TimeAt(-1));
        Assert.Equal(120, span.TimeAt(1.1));
        Assert.Equal(default, PreviewTiming.Resolve(double.NaN, 0, 0));
    }

    [Fact]
    public void LoopMarkersCanBeSetInEitherOrderAndTheEndReturnsToStart()
    {
        var loop = new EditLoop();
        loop.Set(false, 12.5);
        Assert.False(loop.Active);
        loop.Set(true, 13);
        Assert.Equal(12.5, loop.A);
        Assert.Equal(13, loop.B);
        Assert.True(loop.Active);
        Assert.Equal(10, loop.Wrap(10));
        Assert.Equal(12.5, loop.Wrap(13));
        Assert.Equal(12.75, loop.Wrap(35.25));
        loop.Clear();
        Assert.Null(loop.A);
        Assert.Null(loop.B);
        Assert.Equal(35.25, loop.Wrap(35.25));
    }

    [Fact]
    public void ShortIntervalsAreRejectedUntilCorrected()
    {
        var loop = new EditLoop();
        loop.Set(true, 100);
        loop.Set(false, 100);
        Assert.True(loop.TooShort);
        loop.Set(false, 100.049);
        Assert.False(loop.Active);
        loop.Set(false, 100.05);
        Assert.True(loop.Active);
        loop.Set(false, double.NaN);
        Assert.Equal(100.05, loop.B);
    }
}
