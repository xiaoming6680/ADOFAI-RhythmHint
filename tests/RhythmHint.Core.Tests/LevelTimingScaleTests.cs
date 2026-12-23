using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class LevelTimingScaleTests
{
    private static string Chart(string events, int version = 17) =>
        $$"""
        {
          "settings": {"version":{{version}},"bpm":120,"countdownTicks":1},
          "angleData": [0, /* 兼容老关卡 */ "0", null, 0,],
          "actions": [{{events}}]
        }
        """;

    [Fact]
    public void InterleavedSpeedsKeepFileOrderWithinEachOffset()
    {
        var chart = Chart("""
            {"floor":1,"eventType":"SetSpeed","angleOffset":90,"beatsPerMinute":90},
            {"floor":1,"eventType":"SetSpeed","angleOffset":0,"beatsPerMinute":240},
            {"floor":1,"eventType":"SetSpeed","angleOffset":90,"speedType":1,"bpmMultiplier":2},
            {"floor":1,"eventType":"SetSpeed","angleOffset":0,"speedType":"multiplier","bpmMultiplier":"0.5"},
            {"floor":1,"eventType":"SetSpeed","angleOffset":90,"beatsPerMinute":10,"active":"Disabled"}
            """);
        var level = LevelTiming.Read(chart);
        Assert.NotNull(level);
        Assert.Equal(1.2, level.Floors[1].Speed, 5);
        Assert.Equal(1.5, level.Floors[2].Speed);
    }

    [Fact]
    public void ThousandsOfDistinctSpeedOffsetsMatchTheirSortedVersion()
    {
        var speeds = Enumerable.Range(0, 4096).Select(i =>
            $$"""{"floor":1,"eventType":"SetSpeed","angleOffset":{{(i * 0.03125m).ToString(System.Globalization.CultureInfo.InvariantCulture)}},"beatsPerMinute":{{120 + i % 127}}}""").ToArray();
        var sorted = LevelTiming.Read(Chart(string.Join(",", speeds)));
        var reversed = LevelTiming.Read(Chart(string.Join(",", speeds.Reverse())));
        Assert.NotNull(sorted);
        Assert.NotNull(reversed);
        Assert.Equal(sorted.Floors, reversed.Floors);
    }

    [Fact]
    public void LegacyFreeRoamOnlyAdjustsFirstOriginalPauseEvenIfDisabled()
    {
        var chart = Chart("""
            {"floor":1,"eventType":"FreeRoam","duration":"1.25"},
            {"floor":1,"eventType":"Pause","duration":1,"active":false},
            {"floor":1,"eventType":"Pause","duration":2},
            {"floor":2,"eventType":"FreeRoam","duration":1.25},
            {"floor":2,"eventType":"FreeRoam","duration":1.75}
            """, 12);
        var level = LevelTiming.Read(chart);
        Assert.NotNull(level);
        Assert.Equal(1.5, level.Floors[2].Time - level.Floors[1].Time, 5);
        Assert.Equal(1.0, level.Floors[3].Time - level.Floors[2].Time, 5);
    }

    [Fact]
    public void NonFiniteAnglesDoNotPoisonTheTimeline()
    {
        var level = LevelTiming.Read(Chart("""
            {"floor":1,"eventType":"SetSpeed","angleOffset":"NaN","beatsPerMinute":500},
            {"floor":1,"eventType":"SetSpeed","angleOffset":"Infinity","beatsPerMinute":500}
            """));
        Assert.NotNull(level);
        Assert.Equal(1, level.Floors[2].Speed);
        Assert.Null(LevelTiming.Read(Chart("").Replace("null", "NaN")));
    }

    [Fact]
    public void ExtremeTimingsCannotOverflowOrReverseTheClock()
    {
        var level = LevelTiming.Read(Chart("""
            {"floor":1,"eventType":"SetSpeed","beatsPerMinute":1e-44},
            {"floor":1,"eventType":"Pause","duration":"Infinity"},
            {"floor":2,"eventType":"Hold","duration":1500000000}
            """));
        Assert.NotNull(level);
        Assert.Equal(1, level.Floors[1].Speed);
        Assert.True(level.Floors[2].Angle > 0);
        Assert.True(double.IsFinite(level.Floors[3].Time));
        Assert.True(level.Floors[3].Time > level.Floors[2].Time);
    }

    [Fact]
    public void LongChartKeepsCompleteSequenceWithBoundedScratchAllocations()
    {
        var hits = Enumerable.Range(0, 50000).Select(i => new TileHit(i, i * .25, 0, 180)).ToArray();
        DifficultyEstimator.Estimate(hits.Take(128).ToArray());
        long before = GC.GetAllocatedBytesForCurrentThread();
        var estimate = DifficultyEstimator.Estimate(hits);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotNull(estimate.SequenceValues);
        Assert.Equal(38, estimate.SequenceValues.Length);
        Assert.Equal(Math.Log(hits.Length), estimate.Features.Values[0]);
        // 只约束当前线程的托管分配，不依赖机器速度或后台负载。原算法约 500 字节/音。
        Assert.InRange(allocated, 0, 180L * hits.Length);
    }
}
