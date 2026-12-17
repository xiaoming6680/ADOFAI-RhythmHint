using System.Xml.Serialization;
using ClassicOptions = RhythmHint.Core.Classic.FingeringOptions;
using ClassicPlanner = RhythmHint.Core.Classic.NotePlanner;

namespace RhythmHint.Core.Tests;

/// <summary>
/// 2.0.0 之前的四种排法放回来、各自独立（2026-12-16 用户：群里很多人反馈还是之前的好用）。规则本身由 Classic 目录里当时的测试守着，
/// 这里守设置：选哪种就用哪种、调一种不影响别的、旧设置文件怎么接上。
/// </summary>
public sealed class ClassicPlansTests
{
    private static readonly FingeringStyle[] Styles =
    {
        FingeringStyle.TimeReset, FingeringStyle.ReviewPreferenceV1, FingeringStyle.SteadyHands, FingeringStyle.ReviewedTime,
    };

    public static TheoryData<FingeringStyle> All => new(Styles);

    /// <summary>快慢、双押、轮指短串都有的一段，五种排法排出来互不相同。</summary>
    private static List<TileHit> Chart()
    {
        var gaps = new[] { .25, .25, .12, .12, .12, .12, .05, .05, .05, .05, .2, .2, .07, .07, .07, .07, .3 };
        var hits = new List<TileHit>();
        var time = 1.0;
        for (var i = 0; i < 170; i++)
        {
            hits.Add(new TileHit(hits.Count + 1, time, Angle: 180));
            if (i % 11 == 5) hits.Add(new TileHit(hits.Count + 1, time + .01, Angle: 15));
            time += gaps[i % gaps.Length];
        }

        return hits;
    }

    private static string Shape(IEnumerable<PlannedNote> notes) => string.Join(" ", notes.Select(n => string.Join("+", n.Lanes.Keys)));

    private static string Plan(Settings s, int keys = 4) =>
        Shape(new LevelPlans(Chart(), s.ToFingering(levelBeat: .5), Array.Empty<PathPoint>(), new ChartTempo(1, new[] { (1.0, 1.0) }, .5)).Automatic(keys));

    private static Settings With(FingeringStyle? style) => new() { ClassicStyle = style };

    // 350 BPM，三个双押各由相隔 30° 的两块砖组成，两段单点间距约 85.7 ms。
    private static string ChordRun(Settings settings)
    {
        var angles = new[] { 180, 30, 150, 90, 90, 30, 60, 90, 180, 30 };
        var time = 0.0;
        var hits = angles.Select((angle, i) =>
            new TileHit(i + 1, time += angle / 180.0 * (60.0 / 350), Angle: angle)).ToList();
        var notes = new LevelPlans(hits, settings.ToFingering(levelBeat: 60.0 / 175), Array.Empty<PathPoint>()).Automatic(4);
        return string.Join(" ", notes.Select(n => string.Concat(n.Lanes.Keys.Select(lane => "SDJK"[lane]))));
    }

    [Fact]
    public void StandardReservesTheChordHandByDefault()
    {
        var s = With(FingeringStyle.TimeReset);
        var key = s.FingeringKey;
        Assert.True(s.StandardPlan.PreferChordHandInRuns);
        Assert.Equal("JK S D JK S D JK", ChordRun(s));
        s.StandardPlan.PreferChordHandInRuns = false;
        Assert.NotEqual(key, s.FingeringKey);
        Assert.Equal("JK D J SD J D JK", ChordRun(s));

        var read = RoundTrip<Settings>(s);
        Assert.False(read.StandardPlan.PreferChordHandInRuns);
        Assert.Equal(s.FingeringKey, read.FingeringKey);
        Assert.Equal(ChordRun(s), ChordRun(read));
        read.ResetFingering();
        Assert.True(read.StandardPlan.PreferChordHandInRuns);
        Assert.Equal(key, read.FingeringKey);
        Assert.Equal("JK S D JK S D JK", ChordRun(read));
    }

    [Theory]
    [InlineData(false, false, "JK")]
    [InlineData(false, true, "SD")]
    [InlineData(true, false, "SD")]
    [InlineData(true, true, "JK")]
    public void DefaultChordPriorityRespectsBothHandSettings(bool leftHanded, bool otherHand, string chord)
    {
        var s = With(FingeringStyle.TimeReset);
        s.LeftHanded = leftHanded;
        s.StandardPlan.ChordsOnOtherHand = otherHand;
        var notes = ChordRun(s).Split(' ');
        Assert.Equal(new[] { chord, chord, chord }, new[] { notes[0], notes[3], notes[6] });
    }

    [Fact]
    public void OnlyStandardUsesChordAlternation()
    {
        var s = new Settings();
        foreach (var style in Styles.Skip(1).Cast<FingeringStyle?>().Append(null))
        {
            s.ClassicStyle = style;
            s.StandardPlan.PreferChordHandInRuns = true;
            var key = s.FingeringKey;
            var before = Plan(s);
            s.StandardPlan.PreferChordHandInRuns = false;
            Assert.Same(key, s.FingeringKey);
            Assert.Equal(before, Plan(s));
            s.ResetFingering();
            Assert.False(s.StandardPlan.PreferChordHandInRuns);
        }
    }

    private static T RoundTrip<T>(object value)
    {
        var writer = new StringWriter();
        new XmlSerializer(value.GetType()).Serialize(writer, value);
        return (T)new XmlSerializer(typeof(T)).Deserialize(new StringReader(writer.ToString()))!;
    }

    [Fact]
    public void NewInstallUsesTimedGroups()
    {
        var s = new Settings();
        Assert.True(s.MigrateDefaults(newInstall: true));
        Assert.Null(s.ClassicStyle);
        Assert.Null(s.ToFingering().Classic);
        Assert.False(s.MigrateDefaults());
    }

    [Fact]
    public void EveryPlanGivesItsOwnFingering()
    {
        var shapes = Styles.Select(style => Plan(With(style))).Append(Plan(With(null))).ToList();
        Assert.Equal(shapes.Count, shapes.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(All))]
    public void SettingsReachThePlannerUnchanged(FingeringStyle style)
    {
        // 按拍分手要拍线，另由 BeatPlanFollowsTheBeatGrid 守着
        if (style == FingeringStyle.SteadyHands) return;
        var s = With(style);
        s.LeftHanded = true;
        s.ProfileOf(style).ResetWindowMs = 165;
        s.ProfileOf(style).ChordsOnOtherHand = true;
        foreach (var keys in KeyLayout.Modes)
        {
            var expected = ClassicPlanner.Plan(Chart(), new ClassicOptions
            {
                Style = style,
                Keys = keys,
                LeftHanded = true,
                ResetWindow = .165,
                ChordsOnOtherHand = true,
                LevelBeat = .5,
            });
            Assert.Equal(Shape(expected), Plan(s, keys));
        }
    }

    [Fact]
    public void BeatPlanFollowsTheBeatGrid()
    {
        var hits = Chart();
        var options = With(FingeringStyle.SteadyHands).ToFingering(levelBeat: .5);
        var without = Shape(ClassicPlans.Plan(hits, options));
        Assert.NotEqual(without, Plan(With(FingeringStyle.SteadyHands)));
    }

    [Theory]
    [MemberData(nameof(All))]
    public void TuningOnePlanLeavesTheOthersAlone(FingeringStyle style)
    {
        var s = new Settings();
        string At(FingeringStyle? plan)
        {
            s.ClassicStyle = plan;
            return Plan(s);
        }

        var others = Styles.Where(o => o != style).Cast<FingeringStyle?>().Append(null).ToArray();
        var before = others.Select(At).ToList();
        var p = s.ProfileOf(style);
        p.ResetWindowMs = 260;
        p.UseRoll = false;
        p.ChordAngleDeg = 0;
        p.ChordsOnOtherHand = true;
        Assert.Equal(before, others.Select(At));

        // 反过来：调时间分组也不影响旧排法
        s.ClassicStyle = style;
        var own = Plan(s);
        s.ResetWindowMs = 290;
        s.UseRoll = false;
        s.ChordsOnOtherHand = true;
        s.Accent = AccentStrength.High;
        s.SwapLeft4 = s.SwapRight4 = true;
        Assert.Equal(own, Plan(s));
    }

    [Theory]
    [MemberData(nameof(All))]
    public void ChoiceAndValuesSurviveSavingAndOldVersionsStillRead(FingeringStyle style)
    {
        var s = With(style);
        s.ProfileOf(style).ResetWindowMs = 175;
        s.ProfileOf(style).ReviewShortMaxGapMs = 70.5f;
        var read = RoundTrip<Settings>(s);
        Assert.Equal(style, read.ClassicStyle);
        Assert.Equal(175, read.ProfileOf(style).ResetWindowMs);
        Assert.Equal(s.FingeringKey, read.FingeringKey);
        Assert.Equal(Plan(s), Plan(read));

        // 降级：老版本跳过不认识的字段，排法还是这一种（1.5.0 的规则：两个开关优先，再看 Style）
        var writer = new StringWriter();
        new XmlSerializer(typeof(Settings)).Serialize(writer, s);
        var old = (Frozen.Settings150)new XmlSerializer(typeof(Frozen.Settings150)).Deserialize(new StringReader(writer.ToString()))!;
        var active = old.UseReviewedTime ? "ReviewedTime" : old.UseSteadyHands ? "SteadyHands" : old.Style.ToString();
        Assert.Equal(style.ToString(), active);
    }

    [Fact]
    public void UnknownPlanFromALaterVersionFallsBackToTimedGroups()
    {
        var s = new Settings { FingeringPlan = "SomethingNew" };
        Assert.Empty(s.Normalize());
        Assert.Null(s.ClassicStyle);
        Assert.Equal("SomethingNew", s.FingeringPlan); // 原样留着，升回去还在
        Assert.Equal(Plan(new Settings()), Plan(s));
    }

    [Theory]
    [InlineData(FingeringStyle.TimeReset, false, false, FingeringStyle.TimeReset)]
    [InlineData(FingeringStyle.ReviewPreferenceV1, false, false, FingeringStyle.ReviewPreferenceV1)]
    [InlineData(FingeringStyle.ReviewPreferenceV1, true, false, FingeringStyle.SteadyHands)]
    [InlineData(FingeringStyle.TimeReset, false, true, FingeringStyle.ReviewedTime)]
    public void UpgradingStraightFromBefore200KeepsTheOldPlanAndItsValues(FingeringStyle style, bool steady, bool reviewed, FingeringStyle expected)
    {
        var s = new Settings
        {
            DefaultsRevision = 3,
            Style = style,
            UseSteadyHands = steady,
            UseReviewedTime = reviewed,
            ResetWindowMs = 180,
            ChordFocusMs = 300,
            JackWindowMs = 170,
            ChordAngleDeg = 20,
            OuterRoll = false,
            ChordsOnOtherHand = true,
            ReviewShortMaxNotes = 7,
        };
        Assert.True(s.MigrateDefaults());
        Assert.Equal(expected, s.ClassicStyle);
        Assert.Equal((180, 300, 170, 20, false, true), (s.StandardPlan.ResetWindowMs, s.StandardPlan.ChordFocusMs, s.StandardPlan.JackWindowMs,
            s.StandardPlan.ChordAngleDeg, s.StandardPlan.OuterRoll, s.StandardPlan.ChordsOnOtherHand));
        Assert.Equal(7, s.AlternatePlan.ReviewShortMaxNotes);
        Assert.Equal(new FingeringProfile().ResetWindowMs, s.BeatPlan.ResetWindowMs); // 按拍分手用不到，不抄

        // 只接一次：之后换了排法、改了数值都不再动
        s.ClassicStyle = null;
        s.StandardPlan.ResetWindowMs = 120;
        Assert.False(s.MigrateDefaults());
        Assert.Null(s.ClassicStyle);
        Assert.Equal(120, s.StandardPlan.ResetWindowMs);
    }

    [Fact]
    public void FilesFrom200StayOnTimedGroups()
    {
        var s = new Settings { DefaultsRevision = 4, ResetWindowMs = 200, UseSteadyHands = true };
        var before = Plan(s);
        Assert.True(s.MigrateDefaults());
        Assert.Null(s.ClassicStyle);
        Assert.Equal(before, Plan(s));
        Assert.Equal(200, s.StandardPlan.ResetWindowMs);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void RestoringDefaultsOnlyTouchesTheCurrentPlan(FingeringStyle style)
    {
        var s = With(style);
        foreach (var other in Styles) s.ProfileOf(other).ResetWindowMs = 222;
        s.ProfileOf(style).ChordsOnOtherHand = true;
        s.ResetWindowMs = 210;
        s.ResetFingering();
        Assert.Equal(style, s.ClassicStyle);
        Assert.Equal(130, s.ProfileOf(style).ResetWindowMs);
        Assert.True(s.ProfileOf(style).ChordsOnOtherHand); // 用哪只手是习惯，不恢复
        Assert.All(Styles.Where(o => o != style), o => Assert.Equal(222, s.ProfileOf(o).ResetWindowMs));
        Assert.Equal(210, s.ResetWindowMs);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void AutomaticKeyCountGoesByDifficultyLikeBefore200(FingeringStyle style)
    {
        // 2026-12-16 用户：用旧排法时自动选键还是用之前的方法。默认 G1 起 6K、U6 起 8K，只看难度
        var s = With(style);
        KeyCountChoice At(int tier) => s.KeyCountFor(new(Chart(), s.ToFingering(), Array.Empty<PathPoint>()), 1, tier);
        Assert.Equal(new KeyCountChoice(4, KeyCountReason.NoEstimate), At(0));
        Assert.Equal(new KeyCountChoice(4, KeyCountReason.Difficulty), At(20));
        Assert.Equal(6, At(21).Keys);
        Assert.Equal(6, At(45).Keys);
        Assert.Equal(8, At(46).Keys);
        Assert.True(At(46).FollowFile); // 专属手序的键数仍然优先

        // 拖换手间隔不换键数；改起始档位、手动选都照办，改了档位要重新选（指纹变）
        s.ProfileOf(style).ResetWindowMs = 280;
        Assert.Equal(6, At(30).Keys);
        var key = s.FingeringKey;
        s.SixKeysFromTier = 31;
        Assert.NotEqual(key, s.FingeringKey);
        Assert.Equal(4, At(30).Keys);
        s.EightKeysFromTier = KeyCountChooser.Never;
        Assert.Equal(6, At(60).Keys);
        s.AutoKeyCount = false;
        s.KeyCount = 8;
        Assert.Equal(new KeyCountChoice(8, KeyCountReason.Manual), At(1));
    }

    [Fact]
    public void TimedGroupsIgnoreTheTierBoundaries()
    {
        var s = new Settings();
        LevelPlans Plans() => new(Chart(), s.ToFingering(), Array.Empty<PathPoint>());
        var key = s.FingeringKey;
        var before = s.KeyCountFor(Plans(), 1, 30);
        s.SixKeysFromTier = s.EightKeysFromTier = 1;
        Assert.Same(key, s.FingeringKey);
        Assert.Equal(before, s.KeyCountFor(Plans(), 1, 30));
        Assert.Equal(KeyCountReason.Pressure, before.Reason);
    }

    [Fact]
    public void BrokenValuesAreRepairedBeforePlanning()
    {
        var s = With(FingeringStyle.ReviewPreferenceV1);
        s.AlternatePlan = new FingeringProfile
        {
            ResetWindowMs = -5,
            ReviewShortMinGapMs = 90,
            ReviewShortMaxGapMs = 40.5f,
            ReviewShortMinNotes = 9,
            ReviewShortMaxNotes = 3,
            ReviewTimingToleranceMs = float.NaN,
        };
        s.StandardPlan = null!;
        Assert.Contains(nameof(Settings.AlternatePlan), s.Normalize());
        Assert.True(s.AlternatePlan.ReviewShortMinGapMs <= s.AlternatePlan.ReviewShortMaxGapMs);
        Assert.True(s.AlternatePlan.ReviewShortMinNotes <= s.AlternatePlan.ReviewShortMaxNotes);
        Plan(s);
        Assert.Empty(s.Normalize());
    }
}
