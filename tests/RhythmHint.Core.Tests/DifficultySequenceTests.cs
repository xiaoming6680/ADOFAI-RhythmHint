using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class DifficultySequenceTests
{
    // 固定的整数序列，用二进制可精确表示的时间间隔，避开平台随机数和浮点分界的差异。
    private static List<TileHit> Chart(double spacing)
    {
        var hits = new List<TileHit>();
        uint state = 817;
        double time = 0;
        for (int i = 0; i < 3000; i++)
        {
            state = unchecked(1664525u * state + 1013904223u);
            time += spacing * (1 + (state >> 29)) / 4;
            hits.Add(new TileHit(i, time, 0, 180));
        }

        return hits;
    }

    [Theory]
    [InlineData(0.125, 33.75159137, 34)]
    [InlineData(0.03125, 52.98607628, 53)]
    public void EmbeddedModelKeepsTheDisplayedScore(double spacing, double expected, int tier)
    {
        var result = DifficultyEstimator.Estimate(Chart(spacing));
        Assert.NotNull(result.SequenceValues);
        Assert.Equal(38, result.SequenceValues.Length);
        Assert.Equal(38, DifficultyEstimator.SequenceNames.Distinct().Count());
        Assert.Equal(result.Features.Values, result.SequenceValues.Take(15));
        Assert.Equal(expected, result.Score, 6);
        Assert.Equal(tier, result.Tier);
    }

    [Fact]
    public void RegularChartUsesFourKeysAndIgnoresTimeOrigin()
    {
        var hits = Enumerable.Range(0, 1024).Select(i => new TileHit(i, i * 0.25, 0, 180)).ToList();
        var result = DifficultyEstimator.Estimate(hits);
        Assert.Equal(7.23692604, result.Score, 6);
        var settings = new Settings();
        var plans = new LevelPlans(hits, settings.ToFingering(), Array.Empty<PathPoint>());
        Assert.Equal(4, settings.KeyCountFor(plans, 1, result.Tier).Keys);
        var other = hits.Select(t => t with { Time = 2 * t.Time + 32 }).Reverse().ToList();
        Assert.Equal(result.Score, DifficultyEstimator.Estimate(other, 2).Score, 9);
    }

    [Fact]
    public void ShortAndInvalidInputsKeepBaseEstimate()
    {
        var hits = Chart(0.125).Take(20).ToList();
        Assert.NotNull(DifficultyEstimator.Estimate(hits).SequenceValues);
        Assert.Null(DifficultyEstimator.Estimate(hits.Take(19).ToList()).SequenceValues);
        Assert.Null(DifficultyEstimator.Estimate(hits, double.NaN).SequenceValues);
        Assert.Null(DifficultyEstimator.Estimate(hits, 0).SequenceValues);
        Assert.Null(DifficultyEstimator.Estimate(hits.Select(t => t with { Time = 0 }).ToList()).SequenceValues);
        hits[8] = hits[8] with { Time = double.PositiveInfinity };
        Assert.Null(DifficultyEstimator.Estimate(hits).SequenceValues);
    }

    [Fact]
    public void RebuildCacheInvalidatesOnPitchTimeAndAngleEvenInTheSameList()
    {
        var cache = new DifficultyCache();
        var hits = Chart(0.125);
        var first = cache.Estimate(hits);
        Assert.Same(first.SequenceValues, cache.Estimate(hits.ToList()).SequenceValues);
        var faster = cache.Estimate(hits, 4);
        Assert.Equal(53, faster.Tier);
        Assert.NotSame(first.SequenceValues, faster.SequenceValues);
        hits[1000] = hits[1000] with { Time = hits[1000].Time + 0.01 };
        var adjusted = cache.Estimate(hits, 4);
        Assert.NotSame(faster.SequenceValues, adjusted.SequenceValues);
        hits[1000] = hits[1000] with { Angle = double.NaN };
        var angle = cache.Estimate(hits, 4);
        Assert.NotSame(adjusted.SequenceValues, angle.SequenceValues);
        Assert.Same(angle.SequenceValues, cache.Estimate(hits, 4).SequenceValues);
    }
}

