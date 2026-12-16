namespace RhythmHint.Core.Tests;

public sealed class GroupedTimeTests
{
    private static FingeringOptions Options() => new();

    private static TileHit[] Straight(int count, double gap) =>
        Enumerable.Range(0, count).Select(i => new TileHit(i + 1, i * gap, Angle: 180)).ToArray();

    private static string Keys(IEnumerable<PlannedNote> notes) =>
        string.Concat(notes.Select(note => "DFJK"[Assert.Single(note.Lanes).Key]));

    private static string LanesAt(PlannedNote note) => string.Concat(note.Lanes.Keys.Select(lane => "DFJK"[lane]));

    [Theory]
    [InlineData(.250, "JJJJJJJJ")]
    [InlineData(.125, "JFJFJFJF")]
    [InlineData(.0625, "KJDFKJDF")]
    [InlineData(.130, "JFJFJFJF")]
    [InlineData(.065, "KJDFKJDF")]
    public void StraightUsesWholeActionsAtEachSpeed(double gap, string expected) =>
        Assert.Equal(expected, Keys(NotePlanner.Plan(Straight(8, gap), Options())));

    [Theory]
    [InlineData(true, false, "KJDFKJF")]
    [InlineData(false, false, "JFDJKFD")] // 内轮整串倒过来：多出来的一下在开头，J F D 连成楼梯
    [InlineData(true, true, "DFKJDFJ")]
    [InlineData(false, true, "FJKFDJK")]
    public void DirectionAndDominanceOrderTheWholeRun(bool inward, bool left, string expected)
    {
        var options = Options();
        options.OuterRoll = inward;
        options.LeftHanded = left;
        Assert.Equal(expected, Keys(NotePlanner.Plan(Straight(7, .060), options)));
    }

    /// <summary>
    /// 外轮 = 内轮整串倒过来（2026-12-16 用户选定）。复现：创意工坊 2156020621 第 2327–2339 块，13 下快串，间隔 59 毫秒，R = 200；
    /// 原来外轮只把每组两个键对调，排成 J K F D J K F D J K F D J，内轮结尾的楼梯 D F J 变成 F D J，断开了。
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void OutwardKeepsTheStaircaseOfAnOddRun(int keys)
    {
        double[] gaps = [.234, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .0586, .1172, .1172];
        var hits = new List<TileHit> { new(1, 0, Angle: 180) };
        foreach (var gap in gaps) hits.Add(new TileHit(hits.Count + 1, hits[^1].Time + gap, Angle: 180));
        hits[^1] = hits[^1] with { Taps = 2 };
        var names = keys switch { 4 => "DFJK", 6 => "SDFJKL", _ => "ASDFJKL;" };
        string Play(bool inward) => string.Join(" ", NotePlanner.Plan(hits, new FingeringOptions { Keys = keys, ResetWindow = .2, OuterRoll = inward })
            .Select(n => string.Concat(n.Lanes.Keys.OrderBy(k => k).Select(k => names[k]))));
        Assert.Equal("J K J D F K J D F K J D F J F JK", Play(true));
        Assert.Equal("J J F D J K F D J K F D J K F JK", Play(false));
    }

    /// <summary>任意长度的均匀快串：外轮倒着读就是内轮（起手的手可以不同，左右对调后一样）。</summary>
    [Fact]
    public void OutwardIsTheInwardRunPlayedBackwards()
    {
        for (var count = 1; count <= 24; count++)
        {
            var options = Options();
            var inward = NotePlanner.Plan(Straight(count, .05), options).Select(n => Assert.Single(n.Lanes).Key).ToArray();
            options.OuterRoll = false;
            var outward = NotePlanner.Plan(Straight(count, .05), options).Select(n => Assert.Single(n.Lanes).Key).Reverse().ToArray();
            var mirrored = outward.Select(lane => 3 - lane).ToArray();
            Assert.True(inward.SequenceEqual(outward) || inward.SequenceEqual(mirrored), $"{count} 下：{string.Join(' ', inward)} / {string.Join(' ', outward)}");
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void DirectionPreservesHandsSinglesChordsAndAutomaticKeyCount(int keys)
    {
        var hits = Straight(24, .05).Concat(new[]
        {
            new TileHit(25, 2, Angle: 180),
            new TileHit(26, 3, Angle: 180, Taps: 2),
        }).ToArray();
        var settings = new Settings { AutoKeyCount = true };
        var outer = new LevelPlans(hits, settings.ToFingering(), Array.Empty<PathPoint>());
        settings.OutwardRoll = true;
        var inner = new LevelPlans(hits, settings.ToFingering(), Array.Empty<PathPoint>());
        var before = outer.Automatic(keys);
        var after = inner.Automatic(keys);
        var layout = KeyLayout.Of(keys);
        Assert.Equal(before.SelectMany(n => n.Lanes.Keys.Select(layout.HandOf)),
            after.SelectMany(n => n.Lanes.Keys.Select(layout.HandOf)));
        Assert.NotEqual(before[0].Lanes.Keys.Single(), after[0].Lanes.Keys.Single());
        Assert.Equal(before[^2].Lanes, after[^2].Lanes);
        Assert.Equal(before[^1].Lanes, after[^1].Lanes);
        Assert.Equal(settings.KeyCountFor(outer, 1, 10), settings.KeyCountFor(inner, 1, 10));
    }

    [Fact]
    public void DisablingRollsKeepsPrimarySinglesAndHonorsTheConfiguredReset()
    {
        var options = Options();
        options.UseRoll = false;
        Assert.Equal("JFJFJFJF", Keys(NotePlanner.Plan(Straight(8, .04), options)));
        options.ResetWindow = .20;
        Assert.Equal("JFJFJFJF", Keys(NotePlanner.Plan(Straight(8, .16), options)));
        options.UseRoll = true;
        Assert.Equal("KJDFKJDF", Keys(NotePlanner.Plan(Straight(8, .10), options)));
    }

    [Theory]
    [InlineData(false, false, false, "KJDF", "JF", "KJFJJ")]
    [InlineData(false, true, false, "JKDF", "KF", "JKFKK")]
    [InlineData(true, false, false, "KJFD", "JD", "KJDJJ")]
    [InlineData(true, true, false, "JKFD", "KD", "JKDKK")]
    [InlineData(false, true, true, "DFJK", "FK", "DFKFF")]
    [InlineData(true, false, true, "FDKJ", "DJ", "FDJDD")]
    public void HandZonesApplyAfterChoosingHands(bool leftSwap, bool rightSwap, bool leftMain,
        string roll, string alternating, string transition)
    {
        var s = new Settings { LeftHanded = leftMain };
        if (leftSwap) s.SwapRoles(4, 0);
        if (rightSwap) s.SwapRoles(4, 1);
        var options = s.ToFingering();
        Assert.Equal("D F J K", s.KeyLabels);
        Assert.Equal(roll + roll, Keys(NotePlanner.Plan(Straight(8, .06), options)));
        Assert.Equal(alternating, Keys(NotePlanner.Plan(Straight(2, .1), options)));
        Assert.Equal(new string(alternating[0], 4), Keys(NotePlanner.Plan(Straight(4, .25), options)));
        var hits = new[] { 0, .06, .14, .23, .48 }
            .Select((time, i) => new TileHit(i + 1, time, Angle: 180)).ToArray();
        Assert.Equal(transition, Keys(NotePlanner.Plan(hits, options)));
        s.UseRoll = false;
        Assert.Equal(alternating + alternating, Keys(NotePlanner.Plan(Straight(4, .04), s.ToFingering())));
    }

    [Fact]
    public void RebindingHandZonesUsesTheSameKeysForRollsTapsAndChords()
    {
        var s = new Settings();
        void Bind(int hand, int role, string key) => s.AssignZoneKey(4, s.Roles.Lane(KeyLayout.Four, hand, role), key);
        string Play(TileHit[] hits)
        {
            var keys = KeyBindings.Split(s.KeyLabels);
            return string.Concat(NotePlanner.Plan(hits, s.ToFingering()).SelectMany(n => n.Lanes.Keys.Select(l => keys[l])));
        }

        Bind(1, 0, "O");
        Bind(1, 1, "P");
        Bind(0, 0, "W");
        Bind(0, 1, "E");
        Assert.Equal("POEWPOEW", Play(Straight(8, .06)));
        Assert.Equal("OWOW", Play(Straight(4, .1)));
        Assert.Equal("OOOO", Play(Straight(4, .25)));
        var chord = new[] { new TileHit(1, 0, Taps: 2, Multitap: true) };
        Assert.Equal("OP", Play(chord));
        var saved = s.KeyLabels;
        Bind(1, 0, "P"); // 按下同手二号键，应与点「互换」一致，保留轨道。
        Assert.Equal(saved, s.KeyLabels);
        Assert.Equal("OPEW", Play(Straight(4, .06)));
        Assert.Equal("PWPW", Play(Straight(4, .1)));
        Assert.Equal("OP", Play(chord));
        s.LeftHanded = true;
        Assert.Equal("EWOP", Play(Straight(4, .06)));
        Assert.Equal("EW", Play(chord));
        Assert.Equal(new Settings().KeyLabels6, s.KeyLabels6);
        Assert.Equal(new Settings().KeyLabels8, s.KeyLabels8);
    }

    [Fact]
    public void SwappingRolesPreservesHoldTimeAndReleasesTheRightLane()
    {
        var hits = Straight(6, .18);
        hits[0] = hits[0] with { HoldSeconds = .65 };
        var options = Options();
        options.Roles = new HandRoles(false, true);
        var notes = NotePlanner.Plan(hits, options);
        Assert.Equal("KFFFKK", Keys(notes));
        Assert.Equal(.65, notes[0].Lanes[3]);
    }

    [Theory]
    [InlineData(1.0 / 24, true, "KJFJKJFJKJFJ")]
    [InlineData(1.0 / 15, true, "KJFJKJFJKJFJ")]
    [InlineData(1.0 / 15, false, "JFDJJFDJJFDJ")]
    public void SubdivisionReturnsToPrimaryOnTheSurroundingPulse(double unit, bool inward, string expected)
    {
        int[] ticks = [0, 4, 8, 12, 16, 17, 18, 20, 24, 25, 26, 28, 32, 33, 34, 36, 40];
        var hits = ticks.Select((tick, i) => new TileHit(100 + i, 2.5 + tick * unit, Angle: 180)).ToArray();
        var options = Options();
        options.OuterRoll = inward;
        var result = NotePlanner.Plan(hits, options);
        Assert.Equal(expected, Keys(result.Skip(4).Take(12)));
        var unrelatedBeatGrid = new FingeringRhythm(new Dictionary<int, TrackAxis>());
        Assert.Equal(Keys(result), Keys(NotePlanner.Plan(hits, options, unrelatedBeatGrid)));
    }

    [Fact]
    public void MissingTurnAnglesDistinguishAnIsolatedPairFromAContinuousFastRun()
    {
        var hits = new[] { 0, .025, .5, .525, .55, .575 }
            .Select((time, i) => new TileHit(i + 1, time)).ToArray();
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal((1, 2), (notes[0].TileIndex, notes[0].LastTileIndex));
        Assert.Equal(new[] { 2, 3 }, notes[0].Lanes.Keys.ToArray());
        Assert.Equal("KJDF", Keys(notes.Skip(1)));
    }

    [Theory]
    [InlineData(.04076)]
    [InlineData(.066)]
    public void RepeatedSubdivisionsStartTheNextRollOnThePreviousReturnBeat(double unit)
    {
        int[] ticks = [0, 4, 5, 6, 8, 9, 10, 12, 13, 14, 16, 18, 20];
        var hits = ticks.Select((tick, i) => new TileHit(i + 1, tick * unit, Angle: 180)).ToArray();
        Assert.Equal("KJFKJFKJFJ", Keys(NotePlanner.Plan(hits, Options()).Skip(1).Take(10)));
    }

    [Fact]
    public void TwoRepeatedSubdivisionsCanEstablishTheirOwnReturnBeat()
    {
        int[] ticks = [0, 1, 2, 4, 5, 6, 8];
        var hits = ticks.Select((tick, i) => new TileHit(i + 1, tick / 15d, Angle: 180)).ToArray();
        Assert.Equal("KJFKJFJ", Keys(NotePlanner.Plan(hits, Options())));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(.8)]
    public void EstablishedSlowdownContinuesAlternatingAcrossTheSingleHandThreshold(double scale)
    {
        double[] gaps = [.102, .105, .108, .112, .116, .120, .125, .129, .133, .138, .144, .150, .158, .167, .177];
        var hits = new List<TileHit> { new(1, 0, Angle: 180) };
        foreach (var gap in gaps) hits.Add(new TileHit(hits.Count + 1, hits[^1].Time + gap * scale, Angle: 180));
        var options = Options();
        options.ResetWindow = .130 * scale;
        Assert.Equal("JFJFJFJFJFJFJJJJ", Keys(NotePlanner.Plan(hits, options)));
    }

    [Theory]
    [InlineData(.09, .14)]
    [InlineData(.125, .131)]
    public void AnAbruptOrIsolatedTempoChangeUsesTheOrdinaryReset(double fast, double slow)
    {
        var hits = Straight(8, fast);
        for (var i = 3; i < hits.Length; i++) hits[i] = hits[i] with { Time = hits[i - 1].Time + slow };
        Assert.Equal("JFJJJJJJ", Keys(NotePlanner.Plan(hits, Options())));
    }

    [Fact]
    public void ShortAnglePairKeepsTheMainHandsRegularPulseAndBothTileIds()
    {
        var hits = new[] {
            new TileHit(30, 6, Angle: 90), new TileHit(31, 6 + 1d/6, Angle: 180),
            new TileHit(32, 6 + 7d/36, Angle: 30), new TileHit(33, 6 + 1d/3, Angle: 150),
            new TileHit(34, 6 + 5d/12, Angle: 90), new TileHit(35, 6.5, Angle: 90)
        };
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal((31, 32), (notes[1].TileIndex, notes[1].LastTileIndex));
        Assert.Equal(hits[1].Time, notes[1].Time);
        Assert.Equal(new[] { 2, 3 }, notes[1].Lanes.Keys.ToArray());
        Assert.Equal("JJFJ", Keys(notes.Where(n => !n.IsChord)));
    }

    [Theory]
    [InlineData(false, false, "F", "JK")]
    [InlineData(true, false, "J", "DF")]
    [InlineData(false, true, "J", "DF")]
    [InlineData(true, true, "F", "JK")]
    public void IsolatedPickupLeavesTheConfiguredHandFreeForTheDouble(bool left, bool other, string tap, string pair)
    {
        var hits = new[] {
            new TileHit(1, 0), new TileHit(2, .250, Angle: 240),
            new TileHit(3, 1d/3, Angle: 90), new TileHit(4, 1d/3 + .028, Angle: 30),
            new TileHit(5, .8, Angle: 180)
        };
        var options = Options();
        options.LeftHanded = left;
        options.ChordsOnOtherHand = other;
        var notes = NotePlanner.Plan(hits, options);
        Assert.Equal(tap, LanesAt(notes[1]));
        Assert.Equal(pair, LanesAt(notes[2]));
        Assert.Equal((3, 4), (notes[2].TileIndex, notes[2].LastTileIndex));
    }

    [Theory]
    [InlineData(20, "JK")]
    [InlineData(18, "DF")]
    public void EquallySpacedDoublesShareAHandWhenTheirPickupRepeats(int lastPickupTick, string secondChord)
    {
        // The first two doubles in the fast opening require opposite hands. The repeated figure
        // can choose that opening's orientation, but equal double intervals alone are insufficient.
        int[] ticks = [0, 2, 4, 6, 12, 14, lastPickupTick, 22];
        var hits = ticks.Select((t, i) => new TileHit(50 + i, 3 + t / 24d, Angle: 180,
            Taps: i is 0 or 3 or 5 or 7 ? 2 : 1)).ToArray();
        var plan = NotePlanner.Plan(hits, Options());
        Assert.Equal(secondChord, LanesAt(plan[3]));
        Assert.Equal("JK", LanesAt(plan[5]));
        Assert.Equal("JK", LanesAt(plan[7]));
    }

    [Theory]
    [InlineData(.040)]
    [InlineData(.044)]
    public void OutgoingAlternationPutsTheFollowingRollsOnTheDominantHand(double tick)
    {
        int[] times = [0, 6, 8, 14, 16, 22, 24, 26, 28, 30, 32, 33, 34, 36, 38, 40, 41, 42];
        var hits = times.Select((t, i) => new TileHit(i + 1, 1.2 + t * tick, Angle: 180,
            Taps: i is 0 or 2 or 4 or 6 ? 2 : 1)).ToArray();
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal(new[] { "JK", "F", "JK", "F", "JK", "F", "JK", "F", "J", "F", "K", "J", "F", "J", "F", "K", "J", "F" },
            notes.Select(LanesAt));
    }

    [Fact]
    public void ADoubleBeyondSixteenSinglesCanDetermineTheirStartingHand()
    {
        var hits = Straight(21, 1d / 12);
        hits[19] = hits[19] with { Taps = 2 };
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal("FJFJFJFJFJFJFJFJFJF", Keys(notes.Take(19)));
        Assert.Equal("JK", LanesAt(notes[19]));
        Assert.Equal("F", LanesAt(notes[20]));
    }

    [Theory]
    [InlineData(TrackAxis.Horizontal, TrackAxis.Vertical, "JK", "DF")]
    [InlineData(TrackAxis.Vertical, TrackAxis.Horizontal, "DF", "JK")]
    [InlineData(TrackAxis.None, TrackAxis.None, "JK", "DF")]
    public void OriginalTrackAxesBreakATieBetweenEquallyLoadedStarts(TrackAxis first, TrackAxis pickup, string entry, string exit)
    {
        var hits = Straight(4, .1);
        hits[0] = hits[0] with { Taps = 2 };
        hits[3] = hits[3] with { Taps = 2 };
        var axes = new Dictionary<int, TrackAxis> { [1] = first, [2] = pickup };
        var rhythm = new FingeringRhythm(axes);
        var notes = NotePlanner.Plan(hits, Options(), rhythm);
        Assert.Equal(entry, LanesAt(notes[0]));
        Assert.Equal(exit, LanesAt(notes[3]));
    }

    [Fact]
    public void AnOpeningBurstOfFastDoublesKeepsItsStartingHand()
    {
        int[] presses = [2, 2, 1, 2, 2, 2, 2, 2, 1];
        var hits = Straight(presses.Length, .094).Select((h, i) => h with { Taps = presses[i] }).ToArray();
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal(new[] { "JK", "DF", "J", "DF", "JK", "DF", "JK", "DF", "J" }, notes.Select(LanesAt));
    }

    [Fact]
    public void ReservingAChordHandRespectsAnAlreadyHeldPrimary()
    {
        var hits = new[] {
            new TileHit(1, 0, .6, 180), new TileHit(2, .250, Angle: 90),
            new TileHit(3, 1d/3, Angle: 180, Taps: 2), new TileHit(4, .8, Angle: 180)
        };
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal(.6, notes[0].Lanes[2]);
        Assert.Equal("DF", LanesAt(notes[2]));
        Assert.Equal("J", LanesAt(notes[3]));
    }

    [Fact]
    public void ChangingSpeedAfterARollMeasuresRecoveryFromItsLastStrike()
    {
        var hits = new[] { 0, .06, .14, .23, .48 }
            .Select((time, i) => new TileHit(i + 1, time, Angle: 180)).ToArray();
        Assert.Equal("KJFJJ", Keys(NotePlanner.Plan(hits, Options())));
    }

    [Fact]
    public void ALongHoldRemainsOccupiedAcrossMultipleLaterActions()
    {
        var hits = Straight(6, .18);
        hits[0] = hits[0] with { HoldSeconds = .65 };
        var notes = NotePlanner.Plan(hits, Options());
        Assert.Equal("JFFFJJ", Keys(notes));
        Assert.Equal(.65, notes[0].Lanes[2]);
        Assert.Equal(hits.Select(h => (h.TileIndex, h.Time)), notes.Select(n => (n.TileIndex, n.Time)));
    }

    [Fact]
    public void NativeMultitapsKeepTheirPressCountWhenRollsAreOff()
    {
        var hits = Straight(3, .4);
        for (var i = 0; i < hits.Length; i++) hits[i] = hits[i] with { Taps = i + 2, Multitap = true };
        var options = Options();
        options.ChordsOnOtherHand = true;
        options.UseRoll = false;
        var chords = NotePlanner.Plan(hits, options);
        Assert.Equal(new[] { "DF", "DFJ", "DFJK" },
            chords.Select(chord => string.Concat(chord.Lanes.Keys.Select(lane => "DFJK"[lane]))));
        Assert.All(chords, chord => Assert.Equal(chord.TileIndex, chord.LastTileIndex));
    }
}
