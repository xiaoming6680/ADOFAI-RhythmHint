using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class LevelAnalysisTests
{
    private static List<TileHit> Hits() => new() { new(1, 1), new(2, 1.5, Angle: 90), new(3, 2) };

    private static List<PathPoint> Path() => new()
    {
        new(0, 0, 0, 0, false), new(1, 1, 0, 1, true), new(2, 2, 0, 1.5, true), new(3, 3, 0, 2, true),
    };

    private static ChartTempo Tempo() => new(0, new[] { (0d, 1d), (1d, 2d) }, 0.5);

    [Fact]
    public void SameCountAndEndTimeDoNotIdentifyTheChart()
    {
        var level = new LevelAnalysis(Hits(), Path(), Tempo());
        Assert.True(level.Matches(Hits(), Path(), Tempo())); // 未知转角的 NaN 也相同
        var hit = Hits()[1];
        foreach (var changed in new[] { hit with { TileIndex = 8 }, hit with { Angle = 180 }, hit with { Time = 1.6 },
            hit with { HoldSeconds = 0.1 }, hit with { Taps = 2 }, hit with { Multitap = true } })
        {
            var hits = Hits();
            hits[1] = changed;
            Assert.False(level.Matches(hits, Path(), Tempo()));
        }

        var point = Path()[1];
        foreach (var changed in new[] { point with { X = 17 }, point with { Entry = 3 }, point with { IncomingSpeed = 2 } })
        {
            var path = Path();
            path[1] = changed;
            Assert.False(level.Matches(Hits(), path, Tempo()));
        }

        Assert.False(level.Matches(Hits(), Path(), Tempo() with { Start = 0.2 }));
        Assert.False(level.Matches(Hits(), Path(), Tempo() with { Crotchet = 0.25 }));
        Assert.False(level.Matches(Hits(), Path(), Tempo() with { Speeds = new[] { (0d, 1d), (1d, 3d) } }));
    }

    [Fact]
    public async Task PreparedValuesMatchTheUncachedCalculations()
    {
        var level = new LevelAnalysis(Hits(), Path(), Tempo());
        var grid = await Task.Run(() => level.Grid);
        Assert.Same(grid, level.Grid);
        Assert.Equal(BeatGrid.Infer(Hits(), Tempo().Speeds, 0.5, 0, 4).Lines, grid.Lines);
        Assert.Equal(CustomFingering.ChartPrint(Hits()), level.Chart);
        Assert.Equal(PathAngles.Normalize(Path()).Points, level.Path.Points);
    }
}
