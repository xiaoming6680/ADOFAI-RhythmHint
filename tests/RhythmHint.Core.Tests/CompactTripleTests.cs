using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class CompactTripleTests
{
    private static TileHit[] Triple(double gap1 = 15, double gap2 = 15, double angle1 = 30, double angle2 = 30) =>
        new[] { new TileHit(5, 1, Angle: 180), new TileHit(7, 1 + gap1 / 1000, Angle: angle1),
            new TileHit(8, 1 + (gap1 + gap2) / 1000, Angle: angle2) };

    private static string Keys(PlannedNote note, int keys) =>
        string.Concat(note.Lanes.Keys.Select(k => (keys == 6 ? "SDFJKL" : "ASDFJKL;")[k]));

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void WholeTripleUsesThreeFingersAndOneCue(int keys)
    {
        var hits = Triple(angle2: 30.000004);
        var options = new FingeringOptions { Keys = keys };
        var notes = NotePlanner.Plan(hits, options);
        var note = Assert.Single(notes);
        Assert.Equal((5, 8, 1d), (note.TileIndex, note.LastTileIndex, note.Time));
        Assert.Equal("JKL", Keys(note, keys));
        Assert.True(note.IsMultiChord);
        Assert.Equal(1, Assert.Single(HintTiming.Times(notes, hits)));
        Assert.Equal(1.030, hits[2].Time, 6);

        options.UseRoll = false;
        options.Roles = new HandRoles(true, true, true, true, true, true);
        options.ChordsOnOtherHand = true;
        Assert.Equal("SDF", Keys(Assert.Single(NotePlanner.Plan(hits, options)), keys));
        options.LeftHanded = true;
        Assert.Equal("JKL", Keys(Assert.Single(NotePlanner.Plan(hits, options)), keys));
    }

    [Fact]
    public void FourKeysKeepTheSeparateNotesAndTiming()
    {
        var hits = Triple(14.7, 14.7);
        var notes = NotePlanner.Plan(hits, new FingeringOptions());
        Assert.Equal(hits.Select(t => (t.TileIndex, t.Time)), notes.Select(n => (n.TileIndex, n.Time)));
        Assert.All(notes, n => Assert.False(n.IsChord));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void TwoEqualSixthsOfTheFastPulseStillMakeOneTriple(int keys)
    {
        const double beat = 60.0 / 160;
        var hits = Triple(15.625, 15.625);
        var options = new FingeringOptions { Keys = keys, LevelBeat = beat };
        var note = Assert.Single(NotePlanner.Plan(hits, options));
        Assert.Equal((5, 8, "JKL"), (note.TileIndex, note.LastTileIndex, Keys(note, keys)));
        Assert.Equal(1, Assert.Single(HintTiming.Times(new[] { note }, hits)));
        options.UseRoll = false;
        Assert.Single(NotePlanner.Plan(hits, options));
        options.ChordMaxGap = .015;
        Assert.Equal(3, NotePlanner.Plan(hits, options).Count);
    }

    [Theory]
    [InlineData(15.625, 15.625, 30, 30, double.NaN)]
    [InlineData(15.625, 15.625, 30, 30, .25)]
    [InlineData(15.625, 15.625, 22.5, 22.5, .375)]
    [InlineData(14, 17.25, 30, 30, .375)]
    [InlineData(17.5, 17.5, 30, 30, .420)]
    public void ASlowerRollOrUnconfirmedTimingKeepsItsThreeOnsets(double a, double b,
        double angle1, double angle2, double beat)
    {
        var hits = Triple(a, b, angle1, angle2);
        var options = new FingeringOptions { Keys = 8, LevelBeat = beat };
        Assert.Equal(hits.Select(h => h.Time), NotePlanner.Plan(hits, options).Select(n => n.Time));
    }

    [Theory]
    [InlineData(15, 15.01, 30, 30)]  // 首尾超限
    [InlineData(10, 14, 15, 15)]     // 间隔比超限
    [InlineData(0, 10, 15, 15)]
    [InlineData(14, 14, 0, 30)]
    [InlineData(14, 14, double.NaN, 30)]
    [InlineData(14, 14, 30, double.NaN)]
    [InlineData(14, 14, 45, 45)]
    [InlineData(30, 30, 90, 90)]
    [InlineData(13.9, 13.9, 30.2, 30)]
    public void NonCompactTriplesRemainTimed(double first, double second, double a, double b)
    {
        var hits = Triple(first, second, a, b);
        foreach (var keys in new[] { 6, 8 })
        {
            var notes = NotePlanner.Plan(hits, new FingeringOptions { Keys = keys, ChordAngle = 60 });
            Assert.Equal(hits.Select(h => h.Time), notes.Select(n => n.Time));
        }
    }

    [Fact]
    public void HonorsThePlayersStricterChordSettings()
    {
        var hits = Triple(12, 15);
        var o = new FingeringOptions { Keys = 6 };
        Assert.Single(NotePlanner.Plan(hits, o));
        o.ChordAngle = 20;
        Assert.Equal(3, NotePlanner.Plan(hits, o).Count);
        o.ChordAngle = 30;
        o.ChordMaxGap = .010;
        Assert.Equal(3, NotePlanner.Plan(hits, o).Count);
    }

    [Fact]
    public void NoSlidingWindowThroughRollsOrNativeMultitaps()
    {
        var settings = new FingeringOptions { Keys = 8 };
        var four = Triple(8, 8).Append(new TileHit(9, 1.024, Angle: 30)).ToArray();
        Assert.Equal(four.Select(h => h.Time), NotePlanner.Plan(four, settings).Select(n => n.Time));
        var increasing = Triple(10, 20, 30, 60).Append(new TileHit(9, 1.060, Angle: 90)).ToArray();
        Assert.DoesNotContain(NotePlanner.Plan(increasing, settings), n => n.IsMultiChord);
        for (var i = 0; i < 3; i++)
        {
            var hits = Triple();
            hits[i] = hits[i] with { HoldSeconds = .32 };
            var notes = NotePlanner.Plan(hits, settings);
            Assert.Equal(3, notes.Count);
            Assert.Equal(.32, Assert.Single(notes[i].Lanes).Value);
            foreach (var taps in new[] { 1, 3, 6, 8 })
            {
                hits[i] = hits[i] with { Taps = taps, Multitap = true, HoldSeconds = 0 };
                notes = NotePlanner.Plan(hits, settings);
                var single = Assert.Single(notes, n => n.TileIndex == hits[i].TileIndex);
                Assert.Equal(single.TileIndex, single.LastTileIndex);
                Assert.Equal(taps, single.Lanes.Count);
                Assert.Equal(taps + 2, notes.Sum(n => n.Lanes.Count));
            }
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void EquallySpacedTripleChordsAlternateAsActions(int keys)
    {
        var hits = Enumerable.Range(0, 12).Select(i =>
            new TileHit(2231 + i, 280 + i / 3 / 12d + i % 3 / 72d, Angle: i % 3 == 0 ? 120 : 30)).ToList();
        var notes = NotePlanner.Plan(hits, new FingeringOptions { Keys = keys, LevelBeat = 1d / 3 });
        Assert.Equal(new[] { "JKL", "SDF", "JKL", "SDF" }, notes.Select(n => Keys(n, keys)));
        Assert.Equal(new[] { 2231, 2234, 2237, 2240 }, notes.Select(n => n.TileIndex));
        Assert.Equal(new[] { 2233, 2236, 2239, 2242 }, notes.Select(n => n.LastTileIndex));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void TripleDoesNotResetToTheSameHandBeforeJackWindow(int keys)
    {
        var hits = Enumerable.Range(0, 9).Select(i =>
            new TileHit(i + 1, i / 3 * .134 + i % 3 * .01, Angle: i % 3 == 0 ? 180 : 15)).ToArray();
        var o = new FingeringOptions { Keys = keys, ResetWindow = .13, JackWindow = .15 };
        Assert.Equal(new[] { "JKL", "SDF", "JKL" }, NotePlanner.Plan(hits, o).Select(n => Keys(n, keys)));
        o.JackWindow = .12;
        Assert.Equal(new[] { "JKL", "JKL", "JKL" }, NotePlanner.Plan(hits, o).Select(n => Keys(n, keys)));
    }

    // 取等间隔换手段，含紧凑三押、递增三轮、四轮和一处跳过的中旋。
    private static List<TileHit> TriplePhrase(double step = 60d / 170 / 4)
    {
        var hits = new List<TileHit>();
        var slot = 0;
        void Add(params int[] turns)
        {
            var t = 9 + slot++ * step;
            foreach (var angle in turns)
            {
                if (angle != 180) t += step * angle / 180;
                hits.Add(new TileHit(904 + hits.Count + (hits.Count >= 2 ? 1 : 0), t, Angle: angle));
            }
        }
        Add(180, 30, 30);
        Add(180);
        Add(180, 30, 60);
        Add(180, 90);
        Add(180, 90);
        Add(180, 45, 45, 45);
        Add(180, 30, 30);
        Add(180);
        return hits;
    }

    [Theory]
    [InlineData(8, "JKL F L K J D F K J A S D F JKL F")]
    [InlineData(6, "JKL F L K J D F L K J S D F JKL F")]
    public void TripleAnchorsPreserveTheReturnAndOnlyUseAvailableFingers(int keys, string expected)
    {
        var hits = TriplePhrase();
        var options = new FingeringOptions { Keys = keys, LevelBeat = 60d / 170 };
        var notes = NotePlanner.Plan(hits, options);
        Assert.Equal(expected, string.Join(" ", notes.Select(n => Keys(n, keys))));
        var source = hits.ToDictionary(h => h.TileIndex);
        Assert.All(notes, n => Assert.Equal(source[n.TileIndex].Time, n.Time));
        Assert.Equal(hits.Count, notes.Sum(n => n.Lanes.Count));
        Assert.All(notes.SelectMany(n => n.Lanes.Keys).Distinct(), lane =>
        {
            var times = notes.Where(n => n.Lanes.ContainsKey(lane)).Select(n => n.Time).ToArray();
            Assert.All(times.Zip(times.Skip(1)), t => Assert.True(t.Second - t.First > .080));
        });

        options.LeftHanded = true;
        var mirror = NotePlanner.Plan(hits, options);
        Assert.Equal(notes.Count, mirror.Count);
        for (var i = 0; i < notes.Count; i++)
            Assert.Equal(notes[i].Lanes.Keys.Reverse().Select(l => keys - 1 - l), mirror[i].Lanes.Keys);
    }

    [Fact]
    public void PulseNeedsACompleteOrdinaryRunAndRollingEnabled()
    {
        var options = new FingeringOptions { Keys = 8, LevelBeat = 60d / 170 };
        foreach (var change in new Func<TileHit, TileHit>[]
        {
            h => h with { Time = h.Time + .01 },
            h => h with { HoldSeconds = .02 },
            h => h with { Multitap = true },
        })
        {
            var hits = TriplePhrase();
            hits[3] = change(hits[3]);
            var notes = NotePlanner.Plan(hits, options);
            Assert.Equal(2, notes.Count(n => n.IsMultiChord));
            Assert.Contains(notes, n => n.TileIndex == hits[4].TileIndex && n.LastTileIndex == hits[5].TileIndex);
        }
        options.UseRoll = false;
        var taps = NotePlanner.Plan(TriplePhrase(), options);
        Assert.Equal(2, taps.Count(n => n.IsMultiChord));
        Assert.All(taps.Where(n => !n.IsChord), n => Assert.InRange(Assert.Single(n.Lanes).Key, 3, 4));
    }
}
