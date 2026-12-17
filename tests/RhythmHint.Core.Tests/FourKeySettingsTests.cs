using System.Xml.Serialization;

namespace RhythmHint.Core.Tests;

public sealed class FourKeySettingsTests
{
    private static readonly XmlSerializer Serializer = new(typeof(Settings));

    private static Settings Read(string xml) =>
        Assert.IsType<Settings>(Serializer.Deserialize(new StringReader(xml)));

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 21)]
    [InlineData(false, true, 42)]
    [InlineData(true, true, 63)]
    public void OldZoneSwapsSeedAllThreeGesturesOnThatHand(bool left, bool right, int physical)
    {
        var s = Read($"<Settings><SwapLeft4>{(left ? 1 : 0)}</SwapLeft4><SwapRight4>{(right ? 1 : 0)}</SwapRight4></Settings>");
        s.MigrateDefaults();
        Assert.Equal(physical, s.FourKeyMask);
        // 1.5.x 及更早的配置保留原排法，换回时间分组时才使用手区设置。
        Assert.Equal(FingeringStyle.TimeReset, s.ClassicStyle);
        s.ClassicStyle = null;
        Assert.Equal(new FourKeyFingering(0, 3, false), s.ToFingering().Fingers4);
    }

    [Theory]
    [MemberData(nameof(ClassicPlansTests.All), MemberType = typeof(ClassicPlansTests))]
    public void ClassicPlansIgnoreAndPreserveTimedFingerSettings(FingeringStyle style)
    {
        var s = new Settings { ClassicStyle = style };
        var key = s.FingeringKey;
        var hits = Enumerable.Range(0, 12).Select(i => new TileHit(i + 1, .1 * i, Angle: 180)).ToList();
        string Plan() => string.Concat(NotePlanner.Plan(hits, s.ToFingering()).Select(n => "DFJK"[Assert.Single(n.Lanes.Keys)]));
        var before = Plan();
        s.FourKeyMask = 63;
        s.AlternateMin4 = 2;
        s.AlternateReturns4 = true;
        s.Accent = AccentStrength.High;
        Assert.Same(key, s.FingeringKey);
        Assert.Equal(before, Plan());
        s.ResetFingering();
        s.ClassicStyle = null;
        Assert.Equal(new FourKeyFingering(63, 2, true), s.ToFingering().Fingers4);
        Assert.Equal(AccentStrength.High, s.ToFingering().Accent);
        Assert.Equal("KDKDKDKDKDKD", Plan());
    }

    [Fact]
    public void MigratingTheOldRollOptionStillInitializesBothHandsOnce()
    {
        var s = Read("<Settings><OuterRoll>false</OuterRoll></Settings>");
        Assert.True(s.MigrateDefaults());
        Assert.Equal(63, s.FourKeyMask);
        s.FourKeyMask = 32;
        Assert.False(s.MigrateDefaults());
        Assert.Equal(32, s.FourKeyMask);
    }

    [Fact]
    public void FingerSettingsSurviveReloadAndOnlyTheStoredFieldsAppearInXml()
    {
        var s = new Settings { SwapRight4 = true, FourKeyMask = 32, AlternateMin4 = 4, AlternateReturns4 = true, KeyLabels = "E W O P" };
        var writer = new StringWriter();
        Serializer.Serialize(writer, s);
        var xml = writer.ToString();
        Assert.DoesNotContain("<FourKeyMask>", xml);
        Assert.DoesNotContain("<Fingers4>", xml);
        var copy = Read(xml);
        copy.Normalize();
        Assert.Equal(s.FingeringKey, copy.FingeringKey);
        Assert.Equal(s.KeyLabels, copy.KeyLabels);
        Assert.Equal(32, copy.FourKeyMask);
        Assert.Equal(new FourKeyFingering(10, 4, true), copy.ToFingering().Fingers4);
    }

    [Fact]
    public void EditingAnyControlInvalidatesThePlanAndWholeHandSwapPreservesOtherChoices()
    {
        var s = new Settings { KeyCount = 6, AutoKeyCount = true, SwapRight6 = true, SwapLeft8 = true };
        var seen = new HashSet<string> { s.FingeringKey };
        for (var mask = 1; mask <= 63; mask++)
        {
            s.FourKeyMask = mask;
            Assert.True(seen.Add(s.FingeringKey));
            Assert.Same(s.FingeringKey, s.FingeringKey);
        }
        s.AlternateMin4 = 2;
        Assert.True(seen.Add(s.FingeringKey));
        s.AlternateReturns4 = true;
        Assert.True(seen.Add(s.FingeringKey));
        s.FourKeyMask = 32;
        s.SwapRoles(4, 1);
        Assert.Equal(10, s.FourKeyMask);
        s.SwapRoles(4, 0);
        Assert.Equal(31, s.FourKeyMask);
        Assert.True(s.SwapRight6 && s.SwapLeft8);
        Assert.True(s.AutoKeyCount);
        Assert.Equal(6, s.KeyCount);
        s.ResetFingering();
        Assert.Equal(new FourKeyFingering(0, 3, false), s.Fingers4);
        Assert.Equal(0, s.FourKeyMask);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(64, 5)]
    public void InvalidValuesFallBackToTheExistingHandZones(int mask, int min)
    {
        var s = new Settings { FourKeyOverrides = mask, AlternateMin4 = min, SwapLeft4 = true };
        var changed = s.Normalize();
        Assert.Contains(nameof(Settings.FourKeyOverrides), changed);
        Assert.Contains(nameof(Settings.AlternateMin4), changed);
        Assert.Equal(21, s.FourKeyMask);
        Assert.Equal(3, s.AlternateMin4);
        Assert.Empty(s.Normalize());
    }
}
