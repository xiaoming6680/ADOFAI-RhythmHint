using System.Xml.Serialization;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class PulseRollTests
{
    private static FingeringOptions Options(int keys = 6) => new() { Keys = keys, LevelBeat = .375 };

    private static TileHit[] Hits(params double[] ms) =>
        ms.Select((t, i) => new TileHit(31 + i * 2, 8.1 + t / 1000, Angle: 180)).ToArray();

    private static string Keys(IEnumerable<PlannedNote> notes, int keys) =>
        string.Join(" ", notes.Select(n => string.Concat(n.Lanes.Keys.Select(k => (keys switch
        {
            4 => "DFJK",
            6 => "SDFJKL",
            _ => "ASDFJKL;",
        })[k]))));

    private static string Plan(TileHit[] hits, FingeringOptions o) => Keys(NotePlanner.Plan(hits, o), o.Keys);

    private static TileHit[] ChordRoll()
    {
        // 一手四指先落双押，下一手二轮，再回来打三轮、二轮、单点。
        var hits = Hits(0, 10, 30, 60, 120, 180, 240, 270, 300, 360, 420, 480);
        hits[1] = hits[1] with { Angle = 15 };
        return hits;
    }

    [Fact]
    public void EightKeyChordKeepsItsSpanAndReservesTwoInnerFingers()
    {
        var hits = ChordRoll();
        var o = Options(8);
        var notes = NotePlanner.Plan(hits, o);
        Assert.Equal("L; K J D F L K J D F J", Keys(notes, 8));
        Assert.Equal(hits[1].TileIndex, notes[0].LastTileIndex);
        Assert.Equal(hits[0].Time, notes[0].Time);
        Assert.Equal(hits.Skip(2).Select(h => h.Time), notes.Skip(1).Select(n => n.Time));
        o.LeftHanded = true;
        Assert.Equal("AS D F K J S D F K J F", Plan(hits, o));
        o.LeftHanded = false;
        o.ChordsOnOtherHand = true;
        Assert.Equal("AS D F K J S D F K J F", Plan(hits, o));
        o.ChordsOnOtherHand = false;
        o.Roles = new HandRoles(false, false, Right8: true);
        Assert.Equal("L; J K D F L J K D F K", Plan(hits, o));
        o.Roles = default;
        o.OuterRoll = false;
        Assert.Equal("JK L ; F D J K L F D J", Plan(hits, o));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void ChordThenOneTapUsesOnlyThreeFingers(int keys)
    {
        var hits = Hits(0, 17.6, 52.8, 105.6, 211.2, 316.8, 422.4, 440, 475.2, 528, 633.6);
        foreach (var i in new[] { 1, 7 }) hits[i] = hits[i] with { Angle = 30 };
        Assert.Equal("KL J F J F KL J F J", Plan(hits, Options(keys)));
    }

    [Theory]
    [InlineData(13.889, "JKL")]
    [InlineData(15, "JKL")]
    [InlineData(17.6, "L K J")]
    [InlineData(27.778, "L K J")]
    [InlineData(41.667, "L K J")]
    public void OnlyCompactSmallTurnsBecomeOneChord(double unit, string expected)
    {
        var hits = Hits(0, unit, 2 * unit);
        hits[1] = hits[1] with { Angle = 22.5 };
        hits[2] = hits[2] with { Angle = 22.5 };
        Assert.Equal(expected, Plan(hits, Options()));
    }

    [Fact]
    public void ReturnIsMeasuredFromTheFirstStrikeOfTheRoll()
    {
        var hits = Hits(0, 27.78, 55.56, 166.67);
        hits[1] = hits[1] with { Angle = 15 };
        hits[2] = hits[2] with { Angle = 15 };
        Assert.Equal("L K J J", Plan(hits, Options()));
        Assert.Equal("K J F J", Plan(Hits(0, 41.667, 83.333, 166.667), Options()));
        Assert.Equal("K J F J", Plan(Hits(0, 41.667, 83.333, 166.667), Options(8)));
    }

    [Fact]
    public void ThreePartPulseKeepsItsPhaseThroughAlternatingSubdivisions()
    {
        // 起始拍长不对应当前 BPM，第一份时而单点、时而细分为二轮。
        var times = Enumerable.Range(0, 42).SelectMany(i =>
            (i % 3 == 0 ? new[] { 0, 28, 56, 112 } : new[] { 0, 56, 112 }).Select(v => (double)(i * 168 + v)));
        var hits = Hits(times.Append(42 * 168).ToArray());
        var expected = string.Concat(Enumerable.Repeat("K J D F J D F J D F ", 14)) + "J";
        Assert.Equal(expected, Plan(hits, Options()));
        Assert.Equal(expected, Plan(hits, Options(8)));
    }

    [Fact]
    public void ThreeTapPulsesDoNotNeedAChordOrTheOpeningBpm()
    {
        var ms = Enumerable.Range(0, 65).SelectMany(i => new[] { i * 100.01, i * 100.01 + 20, i * 100.01 + 40 });
        var hits = Hits(ms.ToArray());
        Assert.Equal(string.Concat(Enumerable.Repeat("L K J S D F ", 32)) + "L K J", Plan(hits, Options(8)));
    }

    [Theory]
    [InlineData(6, 2, 130)]
    [InlineData(8, 2, 130)]
    [InlineData(8, 2, 150)]
    [InlineData(6, 4, 130)]
    [InlineData(8, 4, 130)]
    public void FastDoubleChordsDoNotScatterTheRollsOnEitherSide(int keys, int parts, int resetMs)
    {
        // 每手 1/4 拍。三轮和二轮交替，中间切到每格两次或四次的独立双押，再按同样的节奏继续。
        var step = 60d / 152 / 4;
        var hits = new List<TileHit>();
        void Add(double slot, double angle = 180) => hits.Add(new TileHit(hits.Count + 1, slot * step, Angle: angle));
        for (var i = 0; i < 18; i += 2)
        {
            if (i == 8)
            {
                for (var j = 0; j < 2 * parts; j++)
                {
                    Add(i + (double)j / parts);
                    Add(i + (j + 1d / 6) / parts, 30);
                }
                continue;
            }
            Add(i);
            Add(i + .25, 90);
            Add(i + .5, 90);
            Add(i + 1);
            Add(i + 1.5);
        }

        var options = Options(keys);
        options.ResetWindow = resetMs / 1000d;
        var notes = NotePlanner.Plan(hits, options);
        var rolls = string.Join(" ", Enumerable.Repeat("L K J D F", 4));
        // 150 ms 换手时，半格双押交替后的同指间隔也小于保护窗口。8K 可以轮完两手再回指。
        var useAll = keys == 8 && (parts == 4 || resetMs == 150);
        var pairs = useAll ? string.Join(" ", Enumerable.Repeat("L; JK AS DF", parts / 2))
            : string.Join(" ", Enumerable.Repeat("JK DF", parts));
        Assert.Equal($"{rolls} {pairs} {rolls}", Keys(notes, keys));
        Assert.Equal(hits.Count, notes.Sum(n => n.Lanes.Count));
        Assert.Equal(2 * parts, notes.Count(n => n.IsChord));
        Assert.All(notes, n => Assert.Equal(hits[n.TileIndex - 1].Time, n.Time));
        Assert.All(notes.Where(n => n.IsChord), n => Assert.Equal(n.TileIndex + 1, n.LastTileIndex));
        if (useAll)
        {
            var last = Enumerable.Repeat(double.NegativeInfinity, keys).ToArray();
            foreach (var note in notes)
            {
                foreach (var lane in note.Lanes.Keys)
                {
                    Assert.True(note.Time - last[lane] >= step - .000001);
                    last[lane] = note.Time;
                }
            }
        }
        options.LeftHanded = true;
        var left = string.Join(" ", Enumerable.Repeat("S D F K J", 4));
        var mirrored = useAll ? string.Join(" ", Enumerable.Repeat("AS DF L; JK", parts / 2))
            : string.Join(" ", Enumerable.Repeat("DF JK", parts));
        Assert.Equal($"{left} {mirrored} {left}", Plan(hits.ToArray(), options));
    }

    [Theory]
    [InlineData(130)]
    [InlineData(150)]
    public void SixKeysSplitOneFourFingerFillAndKeepTheSurroundingPattern(int resetMs)
    {
        // B 是同一格里的两次双押。中间的四个单点用两手各按两个，保留两侧的三轮。
        const string widths = "323232BB333433BB323232";
        var step = 60d / 152 / 4;
        var hits = new List<TileHit>();
        void Add(double slot, double angle = 180) => hits.Add(new TileHit(hits.Count + 1, slot * step, Angle: angle));
        for (var i = 0; i < widths.Length; i++)
        {
            var width = widths[i];
            Add(i);
            if (width == 'B') Add(i + 1d / 12, 30);
            if (width is '3' or '4') Add(i + .25, 90);
            Add(i + .5, width is '3' or '4' ? 90 : 180);
            if (width == 'B') Add(i + .5 + 1d / 12, 30);
            if (width == '4') Add(i + .75, 90);
        }
        var options = Options(6);
        options.ResetWindow = resetMs / 1000d;
        var notes = NotePlanner.Plan(hits, options);
        Assert.Equal("L K J D F L K J D F L K J D F JK DF JK DF " +
            "L K J S D F L K J D F K J S D F L K J DF JK DF JK S D F K J S D F K J S D F K J", Keys(notes, 6));
        Assert.Equal(8, notes.Count(n => n.IsChord));
        Assert.Equal(hits.Count, notes.Sum(n => n.Lanes.Count));
        Assert.All(notes, n => Assert.Equal(hits[n.TileIndex - 1].Time, n.Time));
    }

    [Fact]
    public void AFillOutsideTheRunDoesNotSplitTwoAndThreeFingerRolls()
    {
        // 录屏中同一首歌的后段：先交替三轮、二轮，插入连续三轮和两次四轮。
        // 开头和结尾的节奏都不在这段网格上，不能用整句的起点强行对齐。
        const string widths = "3232323232323233323232323232324432323232323232333232";
        const double unit = 60000d / 152 / 16;
        var times = new List<double> { 0, 71 };
        var at = 186d;
        foreach (var width in widths)
        {
            times.Add(at);
            if (width != '2') times.Add(at + unit);
            times.Add(at + 2 * unit);
            if (width == '4') times.Add(at + 3 * unit);
            at += 4 * unit;
        }
        times.Add(at + 61);
        times.Add(at + 147);
        var hits = Hits(times.ToArray());
        var notes = NotePlanner.Plan(hits, Options(8));
        Assert.Equal(hits.Select(h => h.Time), notes.Select(n => n.Time));
        var expected = string.Join(" ", widths.Select((width, i) => (i % 2, width) switch
        {
            (0, '3') => "L K J",
            (0, '4') => "; L K J",
            (0, _) => "K J",
            (1, '3') => "S D F",
            (1, '4') => "A S D F",
            _ => "D F",
        }));
        Assert.Equal(expected, Keys(notes.Skip(2).Take(hits.Length - 4), 8));
    }

    [Fact]
    public void NarrowLayoutIrregularPulseNativeTapsAndHoldsKeepTheOriginal()
    {
        const string fallback = "JK D F K J D F K J D F";
        Assert.Equal(fallback, Plan(ChordRoll(), Options(4)));
        Assert.Equal(fallback, Plan(ChordRoll(), Options(6)));
        var off = Options(8);
        off.UseRoll = false;
        Assert.Equal("JK F J F J F J F J F J", Plan(ChordRoll(), off));
        var broken = ChordRoll();
        // 格内快慢变化不等于换手点发生变化。
        broken[8] = broken[8] with { Time = broken[8].Time + .02 };
        Assert.Equal("L; K J D F L K J D F J", Plan(broken, Options(8)));
        broken[9] = broken[9] with { Time = broken[9].Time + .02 };
        Assert.Equal(fallback, Plan(broken, Options(8)));
        var native = ChordRoll();
        native[7] = native[7] with { Taps = 2, Multitap = true };
        Assert.Equal("JK D F ; L F JK D F K J", Plan(native, Options(8)));
        var hold = ChordRoll();
        hold[9] = hold[9] with { HoldSeconds = .2 };
        Assert.Equal("JK D F K J A S J F K J", Plan(hold, Options(8)));
        Assert.Equal("J DF A S D F A S D F A S", Plan(ChordRoll().Prepend(new TileHit(1, 0, HoldSeconds: 10)).ToArray(), Options(8)));
        Assert.Equal(string.Join(" ", Enumerable.Repeat("K J D F", 16)), Plan(Hits(Enumerable.Range(0, 64).Select(i => i * 22d).ToArray()), Options(8)));
    }

    [Fact]
    public void FastFourFingerReturnCannotAddAShortJackAtOneRow()
    {
        var hits = Hits(0, 18, 36, 54, 72, 144, 216, 288);
        var o = Options(8);
        Assert.Equal("K J A S J F J F", Plan(hits, o));
        o.JackWindow = .08;
        Assert.Equal("; L K J F J F J", Plan(hits, o));
    }

    [Fact]
    public void GameAndEditorUseOneRollOrderWithoutReplacingTheSavedFingering()
    {
        var hits = ChordRoll();
        var settings = new Settings();
        var plans = new LevelPlans(hits, settings.ToFingering(levelBeat: .375), Array.Empty<PathPoint>());
        var current = plans.Automatic(8);
        var saved = CustomFingering.From(hits, NotePlanner.Plan(hits, new FingeringOptions { Keys = 8, UseRoll = false }), false, 8);
        var variant = new SessionVariant { Fingering = saved };
        plans.AddReferences(variant, Array.Empty<FingeringCandidate>());
        Assert.Same(saved, variant.Fingering);
        Assert.Empty(variant.AdditionalReferences);
        Assert.Equal("L; K J D F L K J D F J", Keys(current, 8));
        Assert.Equal("JK F J F J F J F J F J", Keys(saved.Notes, 8));
        Assert.Same(current, plans.For(AccentStrength.Off, 8));
    }

    [Fact]
    public void ExistingRollSwitchStillControlsThePlan()
    {
        var serializer = new XmlSerializer(typeof(Settings));
        var settings = (Settings)serializer.Deserialize(new StringReader("<Settings><KeyCount>6</KeyCount></Settings>"))!;
        var initial = settings.FingeringKey;
        Assert.True(settings.ToFingering(6).UseRoll);
        settings.UseRoll = false;
        Assert.NotEqual(initial, settings.FingeringKey);
        using var writer = new StringWriter();
        serializer.Serialize(writer, settings);
        var saved = (Settings)serializer.Deserialize(new StringReader(writer.ToString()))!;
        Assert.False(saved.ToFingering(8).UseRoll);
        saved.ResetFingering();
        Assert.True(saved.UseRoll);
    }
}
