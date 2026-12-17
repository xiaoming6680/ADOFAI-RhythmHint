using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

// 本组实测长时间回跳的线程分配量，和其他性能测试一样独立运行。
[Collection(nameof(TimingTests))]
public class PlaybackLanesTests
{
    [Fact]
    public void AllCombinationsKeepSortedLanesAndEachHoldDuration()
    {
        var notes = new List<PlannedNote>();
        for (var mask = 0; mask < 256; mask++)
        {
            var note = new PlannedNote(mask, mask * 0.125);
            for (var lane = 7; lane >= 0; lane--)
            {
                if ((mask & (1 << lane)) != 0)
                    note.Lanes[lane] = lane % 3 == 1 ? 0 : (lane + 1) * 0.2;
            }

            notes.Add(note);
        }

        var cache = new PlaybackLanes(notes);
        for (var i = 0; i < notes.Count; i++)
        {
            var count = cache.LanesOf(i, out var keys, out var durations);
            Assert.Equal(notes[i].Lanes.Keys, keys.Take(count));
            Assert.Equal(notes[i].Lanes.Values, durations.Take(count));
        }
    }

    [Fact]
    public void ForwardBackwardAndCheckpointQueriesMatchOriginalIncludingThirtySecondBoundary()
    {
        var notes = new List<PlannedNote>();
        for (var i = 0; i < 1024; i++)
        {
            var note = new PlannedNote(i, i * 0.0625);
            note.Lanes[0] = i % 43 == 0 ? 1.5 : 0;
            note.Lanes[3] = i % 400 == 0 ? 45 : 0;
            notes.Add(note);
        }

        var cache = new PlaybackLanes(notes);
        var active = new List<ActiveHold>();
        foreach (var next in new[] { 0, 32, 400, 410, 480, 481, 1024, 9999, 1, 0, -1, 41 })
        {
            foreach (var now in new[] { 0, 0.1, 1.5, 30, 30.01, 62, 25.4, 50, 0.0 })
            {
                cache.Active(next, now, active);
                Assert.Equal(Holds.Active(notes, next, now), active);
            }
        }
    }

    [Fact]
    public void LongRunReusesBuffersEvenWhenJumpingBack()
    {
        var notes = Enumerable.Range(0, 20000).Select(i =>
            new PlannedNote(i, i / 200.0) { Lanes = { [i % 8] = i % 35 == 0 ? 2.0 : 0 } }).ToList();
        var cache = new PlaybackLanes(notes);
        var active = new List<ActiveHold>(64);
        cache.Active(1000, 5, active);
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2000; i++)
        {
            var index = (i * 97) % notes.Count;
            cache.Active(index, index / 200.0, active);
            cache.LanesOf(index, out _, out _);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }
}
