using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

/// <summary>自动模式比较实际手序，旧分界只用于读取旧配置。</summary>
public class KeyCountTests
{
    private static LevelPlans Chart(Settings settings, params int[] ms)
    {
        var time = 0;
        var hits = new List<TileHit>();
        for (int i = 0; i < 300; i++)
        {
            hits.Add(new TileHit(i, time / 1000.0, Angle: 180));
            time += ms[i % ms.Length];
        }
        return new LevelPlans(hits, settings.ToFingering(), Array.Empty<PathPoint>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(43)]
    [InlineData(60)]
    public void SameTierCanChooseAnyLayout(int tier)
    {
        var s = new Settings();
        Assert.Equal(4, s.KeyCountFor(Chart(s, 250), 1, tier).Keys);
        Assert.Equal(6, s.KeyCountFor(Chart(s, 70, 40, 50, 80), 1, tier).Keys);
        var eight = s.KeyCountFor(Chart(s, 20, 10, 20, 70), 1, tier);
        Assert.Equal(8, eight.Keys);
        Assert.True(eight.FollowFile);
        Assert.Equal(KeyCountReason.Pressure, eight.Reason);
    }

    [Fact]
    public void RecomputesForOriginalPitchAndStaysOnFourWhenExtraFingersDoNotHelp()
    {
        var s = new Settings();
        var plans = Chart(s, 70, 40, 50, 80);
        Assert.Equal(6, s.KeyCountFor(plans, 1, 30).Keys);
        Assert.Equal(4, s.KeyCountFor(plans, .5, 30).Keys);
        Assert.Equal(6, s.KeyCountFor(plans, 1, 30).Keys);
        Assert.Equal(4, s.KeyCountFor(Chart(s, 25), 1, 60).Keys);
        Assert.Equal(4, s.KeyCountFor(new LevelPlans(Array.Empty<TileHit>(), s.ToFingering(), Array.Empty<PathPoint>()), 1, 0).Keys);
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(6, 6)]
    [InlineData(7, 8)]
    [InlineData(8, 8)]
    [InlineData(12, 8)]
    public void NativeMultitapHasRoomEvenOnShortCharts(int taps, int expected)
    {
        var s = new Settings();
        var hits = new[] { new TileHit(1, 0, Taps: taps, Multitap: true) };
        var plans = new LevelPlans(hits, s.ToFingering(), Array.Empty<PathPoint>());
        var choice = s.KeyCountFor(plans, 1, 0);
        Assert.Equal(new KeyCountChoice(expected, KeyCountReason.Multitap), choice);
        Assert.Equal(Math.Min(taps, 8), plans.Automatic(choice.Keys).Single().Lanes.Count);
    }

    [Fact]
    public void MeasuresHeldKeysChordsAndDensestSlidingWindow()
    {
        var notes = new[]
        {
            new PlannedNote(1, 1.90) { Lanes = { [0] = .4, [1] = 0 } },
            new PlannedNote(2, 1.98) { Lanes = { [0] = 0 } },
            new PlannedNote(3, 2.04) { Lanes = { [0] = 0, [1] = 0 } },
            new PlannedNote(4, 4.0) { Lanes = { [2] = 0 } },
            new PlannedNote(5, 4.13) { Lanes = { [2] = 0 } },
        };
        var p = KeyCountChooser.Measure(notes, 1, .13);
        Assert.Equal(7, p.Presses);
        Assert.Equal(3, p.Repeats);
        Assert.Equal(2, p.Conflicts);
        Assert.Equal(4 - .14 / .13, p.Peak, 6);
        Assert.Equal(p.Peak + 1, p.Load, 6);
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(8, 8)]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    public void ManualKeysIgnoreDifficulty(int setting, int keys)
    {
        var s = new Settings { AutoKeyCount = false, KeyCount = setting };

        var plans = Chart(s, 20, 10, 20, 70);
        Assert.All(new[] { 0, 1, 30, 60 }, tier => Assert.Equal(new KeyCountChoice(keys, KeyCountReason.Manual), s.KeyCountFor(plans, 1, tier)));
        Assert.False(s.KeyCountFor(plans, 1, 50).FollowFile);
    }

    [Theory]
    [InlineData(3, 21, 46, 21, 46)] // 1.5.x 的默认：旧排法还用它，不再换成 P20、U3（2026-12-16）
    [InlineData(3, 21, 50, 21, 50)]
    [InlineData(3, 18, 46, 18, 46)]
    [InlineData(3, 61, 61, 61, 61)]
    [InlineData(4, 20, 43, 21, 46)] // 2.0.0 换成的 P20、U3 换回来
    [InlineData(4, 20, 50, 20, 50)]
    public void TierBoundariesComeBackWithTheClassicPlans(int revision, int six, int eight, int expectedSix, int expectedEight)
    {
        var settings = new Settings
        {
            DefaultsRevision = revision,
            SixKeysFromTier = six,
            EightKeysFromTier = eight,
            ShowPerfectJudgments = false,
            AutoKeyCount = false,
            KeyCount = 6,
        };
        Assert.True(settings.MigrateDefaults());
        Assert.Equal((expectedSix, expectedEight), (settings.SixKeysFromTier, settings.EightKeysFromTier));
        Assert.False(settings.ShowPerfectJudgments);
        Assert.False(settings.AutoKeyCount);
        Assert.Equal(6, settings.KeyCount);
        settings.SixKeysFromTier = 20;
        settings.EightKeysFromTier = 43;
        Assert.False(settings.MigrateDefaults());
        Assert.Equal((20, 43), (settings.SixKeysFromTier, settings.EightKeysFromTier)); // 之后玩家自己调成这样的不动
    }

    [Fact]
    public void LegacyBoundariesDoNotChangePlansOrSelection()
    {
        var s = new Settings();
        var key = s.FingeringKey;
        var plans = Chart(s, 70, 40, 50, 80);
        foreach (var boundary in new[] { 1, 61 })
        {
            s.SixKeysFromTier = s.EightKeysFromTier = boundary;
            Assert.Equal(6, s.KeyCountFor(plans, 1, 30).Keys);
            Assert.Same(key, s.FingeringKey);
        }
    }

    [Fact]
    public void NormalizeFixesKeySettings()
    {
        var s = new Settings { KeyCount = 7, SixKeysFromTier = 50, EightKeysFromTier = 20, KeyLabels6 = null!, KeyLabels8 = null! };
        var changed = s.Normalize();

        Assert.Equal(4, s.KeyCount);
        Assert.Equal((20, 50), (s.SixKeysFromTier, s.EightKeysFromTier));
        Assert.Equal("S D F J K L", s.KeyLabels6);
        Assert.Equal("A S D F J K L ;", s.KeyLabels8);
        Assert.Contains(nameof(Settings.KeyCount), changed);

        var clamp = new Settings { SixKeysFromTier = -3, EightKeysFromTier = 99 };
        clamp.Normalize();
        Assert.Equal((1, 61), (clamp.SixKeysFromTier, clamp.EightKeysFromTier));
    }

    [Fact]
    public void EachKeyCountHasItsOwnKeys()
    {
        var s = new Settings();
        s.SetKeyLabels(6, KeyBindings.Assign(s.KeyLabelsFor(6), 5, "Semicolon", 6));

        Assert.Equal("D F J K", s.KeyLabelsFor(4));
        Assert.Equal("S D F J K Semicolon", s.KeyLabelsFor(6));
        Assert.Equal(8, KeyBindings.Split(s.KeyLabelsFor(8), 8).Length);
        Assert.Equal(";", KeyBindings.Split(s.KeyLabelsFor(8), 8)[7]);
        Assert.Throws<ArgumentOutOfRangeException>(() => KeyBindings.Assign(s.KeyLabels, 4, "A"));
        Assert.Equal(6, s.ToFingering(6).Keys);
        Assert.Equal(4, s.ToFingering().Keys);
    }

    /// <summary>
    /// 设置窗口手区、键位默认改哪一套（2026-12-13 用户：在 6K 关卡里点「互换一号、二号」没变化。设置窗口开着时后方放的是 4K 演示，
    /// 原来按演示选了 4K，互换改的是 4K 那一套）：玩家选过的优先，其次这一关实际用的键数，最后才是后方正在显示的。
    /// </summary>
    [Theory]
    [InlineData(0, 6, 4, 6)] // 6K 关卡里开着设置窗口、后方是 4K 演示：改 6K
    [InlineData(0, 8, 4, 8)]
    [InlineData(4, 6, 4, 4)] // 玩家自己点了 4K
    [InlineData(0, 0, 6, 6)] // 不在关卡里：按演示的键数
    [InlineData(0, 0, 0, 4)] // 都不知道：4K
    [InlineData(0, 5, 4, 4)] // 读不到的键数不当真
    public void EditingKeysPreferThePlayersChoiceThenTheLevel(int picked, int level, int shown, int expected)
    {
        Assert.Equal(expected, KeyLayout.EditingKeys(picked, level, shown));
    }
}
