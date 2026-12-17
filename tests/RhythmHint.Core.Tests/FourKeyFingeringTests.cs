namespace RhythmHint.Core.Tests;

public sealed class FourKeyFingeringTests
{
    private static TileHit[] Hits(params double[] times) =>
        times.Select((t, i) => new TileHit(i + 1, t, Angle: 180)).ToArray();

    private static TileHit[] Straight(int count, double gap) => Hits(Enumerable.Range(0, count).Select(i => i * gap).ToArray());

    private static string Keys(IEnumerable<PlannedNote> notes, string keys = "DFJK") =>
        string.Concat(notes.SelectMany(n => n.Lanes.Keys.Select(l => keys[l])));

    private static string Play(Settings s, TileHit[] hits) => Keys(NotePlanner.Plan(hits, s.ToFingering()));

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(300)]
    public void ExamplesUseTheFourKeyPlannerWithoutChangingLiveSettings(int reset)
    {
        var s = new Settings { KeyCount = 8, AutoKeyCount = false, ResetWindowMs = reset, FourKeyMask = 12 };
        var before = s.FingeringKey;
        var parts = FourKeyExamples.Plan(s);
        Assert.Equal(new[] { 6, 8, 7, 7, 7 }, parts.Select(part => part.Count));
        Assert.Equal("JJFKDK", Keys(parts[0]));
        Assert.Equal("KDKDKJDF", Keys(parts[1]));
        Assert.Equal("KJFKJFJ", Keys(parts[2]));
        Assert.Equal(new[] { 1, 4, 7 }, parts[3].Where(n => n.IsChord).Select(n => n.TileIndex));
        Assert.Equal(2, parts[4].Count(n => n.Lanes.Values.Any(v => v > 0)));
        Assert.Equal(8, s.KeyCount);
        Assert.Same(before, s.FingeringKey);
        s.AlternateMin4 = 2;
        s.AlternateReturns4 = true;
        var alternate = FourKeyExamples.Plan(s);
        Assert.Equal("JKDKDK", Keys(alternate[0]));
        Assert.Equal("KJDKJDK", Keys(alternate[2]));
        s.AlternateMin4 = 4;
        Assert.Equal("JJFJFJ", Keys(FourKeyExamples.Plan(s)[0]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ExampleHoldsOverlapWithoutPressingAnOccupiedKey(bool left, bool rolls)
    {
        var s = new Settings { LeftHanded = left, UseRoll = rolls };
        for (var mask = 0; mask <= FourKeyFingering.All; mask++)
        {
            s.FourKeyMask = mask;
            var holds = FourKeyExamples.Plan(s)[4];
            Assert.True(holds[0].Time + holds[0].Lanes.Values.Single() > holds[1].Time);
            var until = Enumerable.Repeat(double.NegativeInfinity, 4).ToArray();
            foreach (var note in holds)
            {
                foreach (var (lane, duration) in note.Lanes)
                {
                    Assert.True(until[lane] < note.Time, $"Mask {mask}, lane {lane} at {note.Time} held until {until[lane]}");
                    until[lane] = note.Time + duration;
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachOf64ChoicesUsesThePhysicalHandAfterMirroring(bool left)
    {
        var s = new Settings { LeftHanded = left };
        for (var role = 0; role < 4; role++)
        {
            s.SwapLeft4 = (role & 1) != 0;
            s.SwapRight4 = (role & 2) != 0;
            for (var mask = 0; mask < 64; mask++)
            {
                s.FourKeyMask = mask;
                var l = (mask & 1) == 0 ? "F" : "D";
                var r = (mask & 2) == 0 ? "J" : "K";
                var la = (mask & 4) == 0 ? "F" : "D";
                var ra = (mask & 8) == 0 ? "J" : "K";
                var lr = (mask & 16) == 0 ? "DF" : "FD";
                var rr = (mask & 32) == 0 ? "KJ" : "JK";
                var single = left ? l : r;
                var alternating = left ? la + ra : ra + la;
                Assert.Equal(mask, s.FourKeyMask);
                Assert.Equal(single + single, Play(s, Straight(2, .25)));
                Assert.Equal(alternating + alternating, Play(s, Straight(4, .1)));
                Assert.Equal(left ? lr + rr : rr + lr, Play(s, Straight(4, .06)));
            }
        }
    }

    [Theory]
    [InlineData(0, false, "KJFKJFJ")]
    [InlineData(32, false, "JKFJKFJ")]
    [InlineData(42, false, "JKFJKFK")]
    [InlineData(12, false, "KJFKJFJ")]
    [InlineData(12, true, "KJDKJDK")]
    [InlineData(44, true, "JKDJKDK")]
    public void ReturnTapsAreSeparateFromRollsAndAdjacentRuns(int mask, bool alternateReturns, string expected)
    {
        var hits = Hits(0, .042, .084, .168, .210, .252, .336);
        var s = new Settings { FourKeyMask = mask, AlternateMin4 = 2, AlternateReturns4 = alternateReturns };
        Assert.Equal(expected, Play(s, hits));
    }

    [Theory]
    [InlineData(2, "KDJKDK")]
    [InlineData(3, "JFJKDK")]
    [InlineData(4, "JFJJFJ")]
    public void EntireRunIncludesFirstTapButStopsAtAPhraseBoundary(int min, string expected)
    {
        var s = new Settings { FourKeyMask = 12, AlternateMin4 = min };
        Assert.Equal(expected, Play(s, Hits(0, .1, .4, .7, .8, .9)));
    }

    [Fact]
    public void OrdinaryRollDoesNotClaimSubsequentTapsAndDisablingRollsPreservesAlternation()
    {
        var s = new Settings { FourKeyMask = 44 };
        Assert.Equal("JKDKD", Play(s, Hits(0, .04, .12, .20, .28)));
        s.UseRoll = false;
        Assert.Equal("KDKDK", Play(s, Straight(5, .04)));
    }

    [Fact]
    public void DeceleratingPhraseUsesExtendedLinksAndEndsOnTheTapFinger()
    {
        double[] gaps = [.102, .105, .108, .112, .116, .120, .125, .129, .133, .138, .144, .150, .158, .167, .177];
        var hits = Hits(Enumerable.Range(0, gaps.Length + 1).Select(i => gaps.Take(i).Sum()).ToArray());
        Assert.Equal("KDKDKDKDKDKDKJJJ", Play(new Settings { FourKeyMask = 12 }, hits));
    }

    [Fact]
    public void ZoneBindingsChangeDisplayedKeysWithoutChangingTheRollGroup()
    {
        var s = new Settings { KeyLabels = "E W O P" };
        string Bound() => Keys(NotePlanner.Plan(Straight(4, .06), s.ToFingering()), string.Concat(KeyBindings.Split(s.KeyLabels)));
        Assert.Equal("POEW", Bound());
        s.FourKeyMask = 32;
        Assert.Equal("OPEW", Bound());
        Assert.Equal("E W O P", s.KeyLabels);
    }

    [Theory]
    [InlineData(.22, "JKFJK")]
    [InlineData(.219, "JKFKK")]
    public void AChordHoldingTheSelectedFingerProtectsTheTapThroughTheRelease(double seconds, string expected)
    {
        TileHit[] hits = [new(1, 0), new(2, .01, seconds, 10), new(3, .10, .50, 180), new(4, .22, Angle: 180), new(5, .42, Angle: 180)];
        var notes = NotePlanner.Plan(hits, new Settings { FourKeyMask = 3 }.ToFingering());
        Assert.Equal(expected, Keys(notes));
        Assert.Equal(2, notes[0].LastTileIndex);
        Assert.Equal(seconds, notes[0].Lanes[3]);
        Assert.Equal(.5, notes[1].Lanes[1]);
    }

    [Theory]
    [InlineData(.22, "JFKJ")]
    [InlineData(.219, "JFJK")]
    public void ABlockedFirstFingerRevertsBothNotesOfARoll(double seconds, string expected)
    {
        TileHit[] hits = [new(1, 0, seconds, 180), new(2, .1, .5, 180), new(3, .22, Angle: 180), new(4, .26, Angle: 180)];
        var s = new Settings { FourKeyMask = 63 };
        Assert.Equal(expected, Play(s, hits));
    }

    [Fact]
    public void HighAccentAlternationContinuesThroughItsStraightBridge()
    {
        const string directions = "HVHVHHHHHVHVH";
        var axes = Enumerable.Range(0, directions.Length).ToDictionary(i => i + 1,
            i => directions[i] == 'H' ? TrackAxis.Horizontal : TrackAxis.Vertical);
        var hits = Straight(directions.Length, .1875);
        for (var i = 1; i < hits.Length; i++)
            if (directions[i - 1] != directions[i]) hits[i] = hits[i] with { Angle = 90 };
        var rhythm = new FingeringRhythm(axes, axes.Keys.ToDictionary(i => i, _ => 1d));
        var s = new Settings { Accent = AccentStrength.High, FourKeyMask = 12 };
        Assert.Equal("KDKDKDKDKDKDK", Keys(NotePlanner.Plan(hits, s.ToFingering(), rhythm)));
    }

    [Fact]
    public void AccentCreatedRollAndAlternationUseTheFinalHandAndStayIntact()
    {
        const string axes = "HVHVHVHVHVHVHVH.VHVHVHVHVHVHVH";
        var time = 0d;
        var hits = axes.Select((_, i) => new TileHit(i, time += i is 15 or 16 ? 1d / 12 : 1d / 6,
            Angle: i is 15 or 16 ? 45 : 90)).ToArray();
        var rhythm = new FingeringRhythm(hits.ToDictionary(h => h.TileIndex,
            h => axes[h.TileIndex] switch { 'H' => TrackAxis.Horizontal, 'V' => TrackAxis.Vertical, _ => TrackAxis.None }),
            hits.ToDictionary(h => h.TileIndex, _ => 1d));
        var s = new Settings { Accent = AccentStrength.High, FourKeyMask = 32 };
        string PlayAccented() => Keys(NotePlanner.Plan(hits, s.ToFingering(), rhythm));
        Assert.Equal("JKF", PlayAccented().Substring(14, 3));
        s.FourKeyMask = 44;
        Assert.StartsWith("KDKDKDKDKDKDKDJK", PlayAccented());
        s.LeftHanded = true;
        Assert.StartsWith("DKDKDKDKDKDKDKDF", PlayAccented());
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void FourKeyChoicesNeverChangeOtherModes(int keys, bool rolls)
    {
        var hits = Straight(64, .03);
        var s = new Settings { UseRoll = rolls, SwapLeft6 = true, SwapRight8 = true };
        string Plan() => Keys(NotePlanner.Plan(hits, s.ToFingering(keys)), "ASDFJKL;");
        var original = Plan();
        s.FourKeyMask = 63;
        s.AlternateReturns4 = true;
        s.AlternateMin4 = 2;
        Assert.Equal(original, Plan());
    }
}
