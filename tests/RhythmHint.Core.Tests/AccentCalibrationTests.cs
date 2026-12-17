using RhythmHint.Core;
using static RhythmHint.Core.AccentStrength;

namespace RhythmHint.Core.Tests;

/// <summary>用相对间隔和进砖方向构造乐句，不依赖本地谱面或编辑器导出的手序。</summary>
public sealed class AccentCalibrationTests
{
    private sealed class Phrase
    {
        private readonly List<TileHit> hits = new();
        private readonly Dictionary<int, TrackAxis> axes = new();
        private readonly Dictionary<int, double> speeds = new();
        private double time = 4.75;

        public Phrase Add(string directions, double gap, double angle, double hold = 0, double speed = 1)
        {
            foreach (var dir in directions)
            {
                var tile = 71 + hits.Count;
                axes[tile] = dir switch { 'H' => TrackAxis.Horizontal, 'V' => TrackAxis.Vertical, _ => TrackAxis.None };
                speeds[tile] = speed;
                time += gap;
                hits.Add(new TileHit(tile, time, hold, angle));
            }
            return this;
        }

        public List<PlannedNote> Plan(AccentStrength strength, bool left = false, bool rolls = true, bool outer = true,
            double jack = .15, bool opposite = false, int fingers = 0) => NotePlanner.Plan(hits, new FingeringOptions
            {
                Accent = strength,
                LeftHanded = left,
                UseRoll = rolls,
                OuterRoll = outer,
                JackWindow = jack,
                ChordsOnOtherHand = opposite,
                Fingers4 = new FourKeyFingering(fingers),
            }, new FingeringRhythm(axes, speeds));

        public string Keys(AccentStrength strength, bool left = false, bool rolls = true, bool outer = true, int fingers = 0) =>
            string.Concat(Plan(strength, left, rolls, outer, fingers: fingers).Select(n => "DFJK"[Assert.Single(n.Lanes.Keys)]));
    }

    [Theory]
    [InlineData(.16)]
    [InlineData(.178)]
    [InlineData(.19)]
    public void MediumKeepsSlowerDottedSinglesWhileHighReadsTheMissingBeats(double unit)
    {
        var p = new Phrase().Add("HH", 2 * unit, 180);
        for (var i = 0; i < 3; i++)
            p.Add("V", unit, 90).Add("V", 4 * unit, 360).Add("H", unit, 90)
                .Add("V", 3 * unit, 270).Add("H", unit, 90).Add("H", 2 * unit, 180);
        Assert.Equal(new string('J', 20), p.Keys(Regular));
        Assert.Equal("JJFFJFJJFFJFJJFFJFJJ", p.Keys(High));
    }

    [Fact]
    public void MediumRecognisesRepeatedDelayedPickupsBetweenEqualReturns()
    {
        const double unit = .19;
        var p = new Phrase().Add("HHHHH", unit, 180);
        for (var group = 0; group < 3; group++)
            p.Add("V", 3 * unit, 270).Add("HVH", unit, 90)
                .Add("V", 3 * unit, 270).Add("H", unit, 90).Add("H", 2 * unit, 180);
        Assert.StartsWith("JJJJJFJFJFJ", p.Keys(Regular));
        Assert.Equal(new string('J', 26), p.Keys(Off));
    }

    [Fact]
    public void EqualSlowGapsNeedAnActualTurnAndNotJustAVerticalTile()
    {
        var straight = new Phrase().Add("H", .46, 180).Add(".V.H", .345, 135);
        var corners = new Phrase().Add("H", .46, 180).Add("VHVH", .345, 270);
        Assert.Equal("JJJJJ", straight.Keys(High));
        Assert.Equal("JJJJJ", corners.Keys(Regular));
        Assert.Equal("JFJFJ", corners.Keys(High));
        Assert.Equal("FJFJF", corners.Keys(High, left: true));
    }

    [Theory]
    [InlineData(.31)]
    [InlineData(.346)]
    public void RepeatedReturnCornersUseTheAlternateFingersButLeaveTheLeadInAlone(double gap)
    {
        var p = new Phrase().Add("HH", gap * 4 / 3, 180).Add("VHVH", gap, 270)
            .Add("HH", gap * 2 / 3, 180).Add("H", gap * 4 / 3, 180).Add("VHVH", gap, 270);
        const int alternate = 0b00_11_00;
        Assert.Equal("JJFJFJJJJFJFJ", p.Keys(High));
        Assert.Equal("JKDKDKJJKDKDK", p.Keys(High, fingers: alternate));
        Assert.Equal("FDKDKDFFDKDKD", p.Keys(High, left: true, fingers: alternate));
        Assert.Equal(new string('J', 13), p.Keys(Regular, fingers: alternate));
    }

    [Fact]
    public void ASlantedPickupNeedsAnotherVerticalOnTheSamePulse()
    {
        const double unit = .17;
        var p = new Phrase().Add("HH", 2 * unit, 180).Add(".V", 1.5 * unit, 135);
        Assert.Equal("JJJJJJJ", p.Add("H", unit, 90).Add("HH", 2 * unit, 180).Keys(High));
        var supported = new Phrase().Add("HH", 2 * unit, 180).Add(".V", 1.5 * unit, 135)
            .Add("V", 2 * unit, 180).Add("H", unit, 90).Add("HH", 2 * unit, 180);
        Assert.Equal("JJJFFJJJ", supported.Keys(High));
        Assert.Equal(new string('J', 8), supported.Keys(Regular));
    }

    [Theory]
    [InlineData(.167)]
    [InlineData(.203)]
    [InlineData(.24)]
    public void ShortVerticalAnswersDoNotTurnIndependentSlowLinesIntoOffHandSolos(double unit)
    {
        Phrase Straight(int length) => new Phrase().Add("HH", 2 * unit, 180).Add("V", unit, 90)
            .Add(new string('V', length - 1), 2 * unit, 180).Add("H", unit, 90).Add("H", 2 * unit, 180);
        Assert.Equal("JJFFFFJJ", Straight(4).Keys(High));
        foreach (var length in new[] { 5, 9, 28 })
        {
            var p = Straight(length);
            Assert.Equal(p.Keys(Off), p.Keys(High));
            Assert.Equal(p.Keys(Off, left: true), p.Keys(High, left: true));
        }
    }

    [Fact]
    public void BurnLongStraightStartsOnMainHandAndKeepsTheShortAnswersOnEitherSide()
    {
        // 拍长来自原谱。进长句前是 270° 折返，退出时改为半拍，长句从第一下就回主手。
        const double beat = 60d / 148;
        var p = new Phrase().Add("HVH", 1.5 * beat, 270)
            .Add("V", 1.5 * beat, 270).Add(new string('V', 27), beat, 180)
            .Add("H", beat / 2, 90).Add("H", beat, 180)
            .Add("V", beat / 2, 90).Add("V", beat, 180).Add("H", beat / 2, 90);
        Assert.Equal("JFJ" + new string('J', 28) + "JJFFJ", p.Keys(High));
        Assert.Equal("FJF" + new string('F', 28) + "FFJJF", p.Keys(High, left: true));
        Assert.Equal(new string('J', 36), p.Keys(Regular));
        Assert.Equal(p.Keys(Off), p.Keys(Regular));
    }

    [Fact]
    public void AHalfStepWithoutTwoMeasuredAnglesCannotCreateARoll()
    {
        var p = new Phrase().Add("HH", .4, 180).Add(".V", .1, double.NaN)
            .Add("H", .2, 90).Add("H", .4, 180);
        Assert.Equal(p.Keys(Off), p.Keys(High));
        var real = new Phrase().Add("HH", .4, 180).Add(".V", .1, 45)
            .Add("H", .2, 90).Add("H", .4, 180);
        Assert.Equal("JJKFJJ", real.Keys(High, fingers: 0b10_00_00));
    }

    [Fact]
    public void OnlyOneCycleOfRollsDoesNotFlipTheEntryHand()
    {
        const double u = .044;
        var p = new Phrase().Add("VV", 4 * u, 180).Add("H", 2 * u, 90)
            .Add(".H.H", u, 45).Add("H", 4 * u, 180);
        Assert.Equal(p.Keys(Off), p.Keys(Regular));
        Assert.Equal(p.Keys(Off), p.Keys(High));
    }

    [Theory]
    [InlineData(.08)]
    [InlineData(.10)]
    [InlineData(.117)]
    public void HighCanRollOverASplitCornerAndRecoverOnTheSameBeat(double half)
    {
        var p = new Phrase().Add("HH", 4 * half, 180).Add(".V", half, 45)
            .Add("H", 2 * half, 90).Add("H", 4 * half, 180);
        Assert.Equal("JKJFJJ", p.Keys(High));
        Assert.Equal("JJKFJJ", p.Keys(High, outer: false));
        Assert.Equal("FDFJFF", p.Keys(High, left: true));
        Assert.Equal("JJFJJJ", p.Keys(High, rolls: false));
        Assert.Equal(p.Keys(Off), p.Keys(Regular));
        Assert.Equal("JJFJJJ", new Phrase().Add("HH", 4 * half, 180)
            .Add("VH", half, 90).Add("HH", 2 * half, 180).Keys(High));
    }

    [Fact]
    public void ARepeatedRollChangesHandsAsAWholeWithoutAddingARecovery()
    {
        const double u = .044;
        var p = new Phrase().Add("VV", 4 * u, 180).Add("H", 2 * u, 90)
            .Add(".H.H.H.H", u, 45).Add("H", 4 * u, 180);
        Assert.Equal("JJDFKJDFKJFJ", p.Keys(Off));
        Assert.Equal("JFKJDFKJDFJJ", p.Keys(Regular));
        Assert.Equal("JFKJDFKJDFJJ", p.Keys(High));
        Assert.Equal("FJDFKJDFKJFF", p.Keys(High, left: true));
        Assert.Equal("JFJKFDJKFDJJ", p.Keys(Regular, outer: false));
        Assert.Equal(p.Keys(Off), string.Concat(p.Plan(Regular, jack: .2).Select(n => "DFJK"[Assert.Single(n.Lanes.Keys)])));
        Assert.DoesNotContain(p.Keys(High, rolls: false), c => c is 'D' or 'K');
    }

    [Fact]
    public void AVerticalMergedChordCanFollowTheOffbeatWithoutMovingEitherTile()
    {
        var p = new Phrase().Add("H", .32, 180).Add("V", .18, 90).Add(".", .03, 15).Add("H", .15, 75).Add("H", .36, 180);
        var off = p.Plan(Off);
        var high = p.Plan(High);
        Assert.Equal(4, high.Count);
        Assert.Equal(off.Select(x => (x.TileIndex, x.LastTileIndex, x.Time)), high.Select(x => (x.TileIndex, x.LastTileIndex, x.Time)));
        Assert.Equal(new[] { 2, 3 }, off[1].Lanes.Keys);
        Assert.Equal(new[] { 0, 1 }, high[1].Lanes.Keys.Order());
        Assert.Equal(off[1].Lanes, p.Plan(Regular)[1].Lanes);
        Assert.Equal(p.Plan(Off, opposite: true)[1].Lanes, p.Plan(High, opposite: true)[1].Lanes);
        // 前一音如果已在副手，整组移过来会造成 180 ms 的同指回击。
        var crowded = new Phrase().Add("H", .32, 180).Add("H", .09, 180)
            .Add("V", .18, 90).Add(".", .03, 15).Add("H", .15, 75).Add("H", .36, 180);
        Assert.Equal(1, Assert.Single(crowded.Plan(Off)[1].Lanes.Keys));
        Assert.Equal(off[1].Lanes, crowded.Plan(High, jack: .21)[2].Lanes);
    }

    [Theory]
    [InlineData(.35, 2)]
    [InlineData(.46, 1)]
    public void TheFinalHoldFollowsTheRunOnlyWhenItCanReleaseBeforeTheNextPhrase(double duration, int lane)
    {
        var p = new Phrase().Add("HH", .176, 180).Add("V", .088, 90).Add("V", .176, 180)
            .Add("HVHV", .088, 90).Add("H", .088, 90, hold: duration).Add("H", .528, 540);
        foreach (var mode in new[] { Regular, High })
        {
            var before = p.Plan(Off);
            var after = p.Plan(mode);
            Assert.Equal(before.Select(n => n.Time), after.Select(n => n.Time));
            Assert.Equal(1, Assert.Single(before[8].Lanes.Keys));
            Assert.Equal(duration, Assert.Single(after[8].Lanes).Value);
            Assert.Equal(lane, Assert.Single(after[8].Lanes.Keys));
            Assert.Equal(lane == 2 ? "FJFJFJ" : "JFJFJF", p.Keys(mode).Substring(3, 6));
        }
    }
}
