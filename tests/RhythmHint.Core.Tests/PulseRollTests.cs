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
        Assert.Equal("JK F D S J K F D S J K", Plan(hits, o)); // 外轮是内轮整串倒过来：每只手往外滚，收在拍点上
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
