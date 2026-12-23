using System;
using System.Collections.Generic;
using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

public class ReplayTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(2.0)]
    public void SongTimeAndTickRoundTrip(double pitch)
    {
        const long offset = 123_456_789;
        const double zero = 5_000.25, calibration = 0.032;
        var tick = ReplayTiming.Tick(42.4567891, offset, zero, calibration, pitch);
        var back = ReplayTiming.SongTime(tick, offset, zero, calibration, pitch);
        // 时间戳 100 纳秒一格，换回来的误差在半格以内（换成歌曲时间再乘 pitch）
        Assert.InRange(Math.Abs(back - 42.4567891), 0, 0.5e-7 * pitch + 1e-12);
    }

    [Fact]
    public void JudgementOffsetDoesNotDependOnReplayClock()
    {
        // 录制：玩家在歌曲时间 10.020 按下，砖块在 10.000，pitch 1 → 偏慢 20 毫秒
        const double entry = 10.0;
        var recordedTick = ReplayTiming.Tick(10.020, 900, 3.5, 0.010, 1.0);
        var t = ReplayTiming.SongTime(recordedTick, 900, 3.5, 0.010, 1.0);

        // 回放：输入偏移、起点、offsetTick 都不同，游戏用自己的公式算偏差，得到的仍是同一个歌曲时间差
        const long offset2 = 77_000_000;
        const double zero2 = 812.75, cal2 = -0.015;
        var replayTick = ReplayTiming.Tick(t, offset2, zero2, cal2, 1.0);
        var gameDiffSeconds = (replayTick - offset2) / (double)ReplayTiming.TicksPerSecond - (entry / 1.0 + zero2 + cal2);
        Assert.Equal(0.020, gameDiffSeconds, 6);
    }

    [Fact]
    public void HalfSpeedDoublesRealTimeButKeepsSongTime()
    {
        const double entry = 10.0;
        var tick = ReplayTiming.Tick(10.020, 0, 1.0, 0.0, 0.5);
        var gameDiffSeconds = tick / (double)ReplayTiming.TicksPerSecond - (entry / 0.5 + 1.0);
        Assert.Equal(0.040, gameDiffSeconds, 6);
        Assert.Equal(20.0, ReplayTiming.OffsetMs(10.020, entry, 1.0), 6);
    }

    [Theory]
    [InlineData("died", 10, 30.0, 20.0)]
    [InlineData("died", 5, 30.0, 25.0)]
    [InlineData("died", 10, 5.0, 1.0)] // 短局：从第一下开始
    [InlineData("died", 0, 30.0, null)] // 设成从头
    [InlineData("won", 10, 30.0, null)] // 通关的局从头
    public void HotkeyReplayStartsShortlyBeforeDeath(string result, int seconds, double end, double? expected)
    {
        // 2026-12-14 用户：观看刚才这一局时从死亡前几秒开始，暂停在那里
        var recording = new ReplayRecording { Result = result, EndT = end };
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, Advanced = true });
        Assert.Equal(expected, ReplayPlan.StartNearEnd(recording, seconds));
    }

    private static ReplayRecording Sample()
    {
        var recording = new ReplayRecording { StartFloor = 0, Pitch = 1 };
        // 第 1、2 块单押，第 3、4 块伪双押（同一时刻两个键），第 5 块单押
        recording.Keys.AddRange(new[]
        {
            new ReplayKey { T = 1.00, Down = true, Key = 1, Label = "J" },
            new ReplayKey { T = 1.05, Down = false, Key = 1, Label = "J" },
            new ReplayKey { T = 1.50, Down = true, Key = 2, Label = "F" },
            new ReplayKey { T = 1.55, Down = false, Key = 2, Label = "F" },
            new ReplayKey { T = 2.00, Down = true, Key = 1, Label = "J" },
            new ReplayKey { T = 2.00, Down = true, Key = 3, Label = "K" },
            new ReplayKey { T = 2.06, Down = false, Key = 1, Label = "J" },
            new ReplayKey { T = 2.07, Down = false, Key = 3, Label = "K" },
            new ReplayKey { T = 2.50, Down = true, Key = 2, Label = "F" },
        });
        recording.Hits.AddRange(new[]
        {
            new ReplayHit { Floor = 1, T = 1.00, Ms = 3, Margin = "Perfect", Advanced = true, KeyIndex = 0 },
            new ReplayHit { Floor = 2, T = 1.50, Ms = -5, Margin = "Perfect", Advanced = true, KeyIndex = 2 },
            new ReplayHit { Floor = 3, T = 2.00, Ms = 1, Margin = "Perfect", Advanced = true, KeyIndex = 4 },
            new ReplayHit { Floor = 4, T = 2.00, Ms = -18, Margin = "EarlyPerfect", Advanced = true, KeyIndex = 5 },
            new ReplayHit { Floor = 5, T = 2.50, Ms = 30, Margin = "LatePerfect", Advanced = true, KeyIndex = 8 },
        });
        return recording;
    }

    [Fact]
    public void PauseKeyIsDroppedWhenLoadingAndHitIndexesFollow()
    {
        // 2026-12-14 用户：打到一半按 Esc 暂停，录进回放后重演时游戏也暂停、之后中断
        var recording = new ReplayRecording { Result = "died" };
        recording.Keys.Add(new ReplayKey { T = 1.0, Down = true, Label = "D" });
        recording.Keys.Add(new ReplayKey { T = 1.1, Down = false, Label = "D" });
        recording.Keys.Add(new ReplayKey { T = 2.0, Down = true, Label = "Escape" });
        recording.Keys.Add(new ReplayKey { T = 3.0, Down = true, Label = "J" });
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, KeyIndex = 0 });
        recording.Hits.Add(new ReplayHit { Floor = 2, T = 3.0, KeyIndex = 3 });

        var loaded = ReplayRecording.FromJson(recording.ToJson());

        Assert.Equal(new[] { "D", "D", "J" }, loaded.Keys.Select(k => k.Label));
        Assert.Equal(new[] { 0, 2 }, loaded.Hits.Select(h => h.KeyIndex));
        Assert.Equal("J", loaded.Keys[loaded.Hits[1].KeyIndex].Label);
    }

    [Theory]
    [InlineData("won", "FailMiss", false, true)]
    [InlineData("quit", "FailOverload", false, true)]
    [InlineData("died", "FailMiss", false, false)]
    [InlineData("won", "XPerfect", false, false)]
    [InlineData("died", "XPerfect", true, true)]
    [InlineData("died-overload", "FailOverload", false, false)] // 过载死的也是死了：原来读进来被当成不死模式，重演时不会死
    [InlineData("died-overload", "FailOverload", true, false)] // 被上面那个错误改写过再存下来的（改保留标记时整份重写）
    [InlineData("died-multipress", "FailMiss", false, false)]
    public void NoFailIsKeptOrInferredFromASurvivedMiss(string result, string margin, bool recorded, bool expected)
    {
        // 2026-12-14 用户：编辑器里开着不死模式录的一局（开头几块漏按），从主菜单打开在第 1 块漏按处死掉
        var recording = new ReplayRecording { Result = result, NoFail = recorded };
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, KeyIndex = -1, Margin = margin, Advanced = true });

        Assert.Equal(expected, ReplayRecording.FromJson(recording.ToJson()).NoFail);
    }

    [Fact]
    public void HoldEndJudgmentIsLinkedToTheReleaseWhenLoading()
    {
        // 2026-12-14 查 Light Years Away：长按砖结尾的判定和松开同一时刻，以前录制只对按下，读进来时补上
        var recording = new ReplayRecording { Result = "won" };
        recording.Keys.Add(new ReplayKey { T = 1.0, Down = true, Label = "J" });
        recording.Keys.Add(new ReplayKey { T = 2.0, Down = false, Label = "J" });
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, KeyIndex = 0, Margin = "XPerfect", Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 2, T = 2.0, KeyIndex = -1, Margin = "PerfectPlus", Ms = 40, Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 3, T = 2.0, KeyIndex = -1, Margin = "Midspin", Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 4, T = 2.5, KeyIndex = -1, Margin = "FailMiss", Ms = 90, Advanced = true });

        var loaded = ReplayRecording.FromJson(recording.ToJson());

        Assert.Equal(new[] { 0, 1, -1, -1 }, loaded.Hits.Select(h => h.KeyIndex));
        var analysis = new ReplayAnalysis(loaded);
        var release = analysis.Presses.Single(p => p.Floor == 2);
        Assert.True(release.Release);
        Assert.False(release.Timed);
        Assert.Equal("J", release.Key);
    }

    [Fact]
    public void AutomaticAdvancesAreNotPressesAndMissesStayOutOfTheTimingStats()
    {
        // 自动砖：游戏照常给快慢判定，但没有按键；不死模式下的漏按：没有按键，偏差是星球越过砖的时刻
        var recording = new ReplayRecording { Result = "won" };
        recording.Keys.Add(new ReplayKey { T = 1.0, Down = true, Label = "D" });
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, KeyIndex = 0, Margin = "XPerfect", Ms = 10, Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 2, T = 1.5, KeyIndex = -1, Margin = "XPerfect", Ms = 0, Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 3, T = 2.0, KeyIndex = -1, Margin = "FailMiss", Ms = 95, Advanced = true });

        var analysis = new ReplayAnalysis(recording);

        Assert.Equal(new[] { 1, 3 }, analysis.Presses.Select(p => p.Floor));
        Assert.Equal(1, analysis.StatCount);
        Assert.Equal(10, analysis.Mean, 6);
        Assert.Equal(1, analysis.Histogram(10, 60).Sum());
        Assert.Contains(analysis.Mistakes, p => p.Floor == 3);
    }

    [Fact]
    public void FirstKeySkipsKeysPressedBeforeArrivingOnAnAutoTile()
    {
        // 第 2、3 块是自动砖：其间按的键游戏不理。从第 3 块重开时，这些键不能在重开后补进去
        var recording = new ReplayRecording { Result = "won" };
        recording.Keys.Add(new ReplayKey { T = 1.0, Down = true, Label = "D" });
        recording.Keys.Add(new ReplayKey { T = 1.1, Down = false, Label = "D" });
        recording.Keys.Add(new ReplayKey { T = 1.6, Down = true, Label = "J" });
        recording.Keys.Add(new ReplayKey { T = 1.7, Down = false, Label = "J" });
        recording.Keys.Add(new ReplayKey { T = 3.0, Down = true, Label = "D" });
        recording.Hits.Add(new ReplayHit { Floor = 1, T = 1.0, KeyIndex = 0, Margin = "XPerfect", Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 2, T = 2.0, KeyIndex = -1, Margin = "XPerfect", Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 3, T = 2.5, KeyIndex = -1, Margin = "XPerfect", Advanced = true });
        recording.Hits.Add(new ReplayHit { Floor = 4, T = 3.0, KeyIndex = 4, Margin = "XPerfect", Advanced = true });

        Assert.Equal(4, ReplayPlan.FirstKeyFrom(recording, 3));
    }

    [Fact]
    public void SeekFloorSkipsTilesThatCannotBeRestartPoints()
    {
        var recording = new ReplayRecording { Result = "won" };
        for (var floor = 1; floor <= 5; floor++)
        {
            recording.Hits.Add(new ReplayHit { Floor = floor, T = floor, KeyIndex = -1, Margin = "XPerfect", Advanced = true });
        }

        Assert.Equal(4, ReplayPlan.SeekFloor(recording, 4.5));
        Assert.Equal(3, ReplayPlan.SeekFloor(recording, 4.5, canStart: floor => floor != 4));
    }

    [Fact]
    public void KeylessHitsOnlyNeedToArriveWhenComparing()
    {
        // 自动砖、漏按的时刻按帧算，重演时差几毫秒到几十毫秒；只看星球到没到这块砖
        var recorded = new[]
        {
            new ReplayHit { Floor = 1, T = 1.0, KeyIndex = 0, Margin = "XPerfect", Ms = 5, Advanced = true },
            new ReplayHit { Floor = 2, T = 1.5, KeyIndex = -1, Margin = "FailMiss", Ms = 150, Advanced = true },
        };
        var replayed = new[]
        {
            new ReplayHit { Floor = 1, T = 1.0, Margin = "XPerfect", Ms = 5, Advanced = true },
            new ReplayHit { Floor = 2, T = 1.45, Margin = "FailMiss", Ms = 100, Advanced = true },
        };

        Assert.Null(ReplayPlan.FirstMismatch(recorded, replayed, 0));
    }

    [Theory]
    [InlineData(false, false, "died")]
    [InlineData(true, false, "died-overload")]
    [InlineData(true, true, "died-multipress")] // 同时按键过多时游戏两个都给
    public void DeathResultTellsTooManyKeysFromPressingTooEarly(bool overload, bool multipress, string expected) =>
        Assert.Equal(expected, ReplayRecording.DeathResult(overload, multipress));

    [Theory]
    [InlineData("quit", 30, true)]
    [InlineData("won", 30, true)]
    [InlineData("quit", 29.9, false)] // 还没到录制的结尾就死了：真的对不上
    [InlineData("died", 30, false)]
    [InlineData("died-overload", 31, false)]
    public void DyingAfterTheRecordingEndedIsNotAnInterruption(string result, double songTime, bool expected) =>
        Assert.Equal(expected, ReplayPlan.Outlived(new ReplayRecording { Result = result, EndT = 30 }, songTime));

    [Fact]
    public void ARunLeftMidwayStopsRightWhereItEnded()
    {
        // 退出以后没有按键了：等 0.3 秒的话，快的谱里星球已经冲过去死掉，中途退出的一局会被写成「重演中断」
        Assert.Equal(30, ReplayPlan.StopTime(new ReplayRecording { Result = "quit", EndT = 30 }));
        Assert.Equal(30.3, ReplayPlan.StopTime(new ReplayRecording { Result = "died", EndT = 30 }), 6);
    }

    [Fact]
    public void FirstKeyFromStartIsZero() => Assert.Equal(0, ReplayPlan.FirstKeyFrom(Sample(), 0));

    [Fact]
    public void FirstKeySkipsThePressThatLandedOnTheStartFloor()
    {
        // 从第 2 块重开：让星球落到第 2 块的是第 2 个事件（F 按下），从它的下一个（F 松开）开始送
        Assert.Equal(3, ReplayPlan.FirstKeyFrom(Sample(), 2));
    }

    [Fact]
    public void FirstKeySkipsBothKeysOfAChordButKeepsReleases()
    {
        // 从第 4 块（伪双押的第二块）重开：两个同时按下的键都跳过，松开照常送
        Assert.Equal(6, ReplayPlan.FirstKeyFrom(Sample(), 4));
    }

    [Fact]
    public void SeekFloorPicksTheLastHitBeforeTheTime()
    {
        var recording = Sample();
        Assert.Equal(2, ReplayPlan.SeekFloor(recording, 1.9));
        Assert.Equal(4, ReplayPlan.SeekFloor(recording, 2.2));
        Assert.Equal(0, ReplayPlan.SeekFloor(recording, 0.5));
    }

    [Fact]
    public void CompareFindsDifferentAndMissingHits()
    {
        var recording = Sample();
        var replayed = new List<ReplayHit>
        {
            new() { Floor = 3, T = 2.00, Ms = 1.0004, Margin = "Perfect", Advanced = true },
            new() { Floor = 4, T = 2.00, Ms = -18, Margin = "VeryEarly", Advanced = true },
            new() { Floor = 5, T = 2.49, Ms = -100, Margin = "TooEarly", Advanced = false },
        };
        var result = ReplayPlan.Compare(recording.Hits, replayed, 2);
        Assert.Equal(2, result.Matched);
        Assert.Single(result.Different);
        Assert.Equal(4, result.Different[0].Recorded.Floor);
        Assert.Single(result.Missing);
        Assert.Equal(5, result.Missing[0].Floor);
        Assert.InRange(result.MaxMsError, 0.0003, 0.0005);
    }

    [Fact]
    public void FirstMismatchFindsThePressTheGameDidNotTake()
    {
        // 2026-12-09 Avantgarde：第 10 块那一下游戏没有判定，第 11 块那一下被拿去判第 10 块（晚 1.2 秒）
        var recorded = new List<ReplayHit>
        {
            new() { Floor = 9, T = 9.6153, Ms = 15.28, Margin = "XPerfect", Advanced = true, KeyIndex = 16 },
            new() { Floor = 10, T = 10.8116, Ms = 11.62, Margin = "XPerfect", Advanced = true, KeyIndex = 18 },
            new() { Floor = 11, T = 12.0007, Ms = 0.70, Margin = "XPerfect", Advanced = true, KeyIndex = 20 },
        };
        var replayed = new List<ReplayHit>
        {
            new() { Floor = 9, T = 9.6153, Ms = 15.28, Margin = "XPerfect", Advanced = true },
            new() { Floor = 10, T = 12.0007, Ms = 1200.70, Margin = "XPerfect", Advanced = true },
        };
        var miss = ReplayPlan.FirstMismatch(recorded, replayed, 0);
        Assert.Equal(10, miss?.Floor);
        Assert.Contains("没有判定", ReplayPlan.ExplainMismatch(miss!, replayed));
        Assert.Contains("算作第 10 块", ReplayPlan.ExplainMismatch(recorded[2], replayed));
    }

    [Fact]
    public void FirstMismatchIsNullWhenEveryPressMatches()
    {
        var recording = Sample();
        var replayed = recording.Hits.Select(h => new ReplayHit { Floor = h.Floor, T = h.T, Ms = h.Ms + 0.001, Margin = h.Margin, Advanced = true }).ToList();
        Assert.Null(ReplayPlan.FirstMismatch(recording.Hits, replayed, 0));
        Assert.Equal(3, ReplayPlan.FirstMismatch(recording.Hits, replayed.Take(2).ToList(), 0)?.Floor);
    }

    [Fact]
    public void ExpectationsFollowTheInjectedKey()
    {
        var expectations = new ReplayExpectations(Sample());
        // 伪双押：同一个时间戳注入两个按下（第 4、5 个按键），游戏先判第 3 块、再判第 4 块
        expectations.Injected(500, 4);
        expectations.Injected(500, 5);
        Assert.Equal("Perfect", expectations.Take(500, 3)?.Margin);
        Assert.Equal("EarlyPerfect", expectations.Take(500, 4)?.Margin);
        Assert.Null(expectations.Take(500, 5));
        Assert.Null(expectations.Take(999, 5));
    }

    [Fact]
    public void ExpectationsFallBackWhenTheFloorDiffers()
    {
        var expectations = new ReplayExpectations(Sample());
        expectations.Injected(100, 8);
        Assert.Equal("LatePerfect", expectations.Take(100, 7)?.Margin);
    }

    [Fact]
    public void RecordingRoundTripsThroughJson()
    {
        var recording = Sample();
        recording.Title = "Artist - Song";
        var back = ReplayRecording.FromJson(recording.ToJson());
        Assert.Equal(ReplayRecording.FormatName, back.Format);
        Assert.Equal(recording.Keys.Count, back.Keys.Count);
        Assert.Equal("K", back.Keys[5].Label);
        Assert.Equal(-18, back.Hits[3].Ms);
        Assert.Contains("\"schemaVersion\":1", recording.ToJson());
    }

    [Fact]
    public void ReleaseLookupCanMoveBackAndStillPrefersReleasesAtTheSameTime()
    {
        var r = new ReplayRecording();
        for (var i = 0; i < 100; i++)
        {
            r.Keys.Add(new ReplayKey { T = i, Down = true });
            r.Keys.Add(new ReplayKey { T = i, Down = false });
        }

        var order = new[] { 19, 35, 42, 42, 65, 0, 99, 98 };
        foreach (var i in order) r.Hits.Add(new ReplayHit { T = i + .0000001, Margin = "Perfect" });
        r.LinkReleases();
        Assert.Equal(order.Select(i => 2 * i + 1), r.Hits.Select(h => h.KeyIndex));
    }

    [Fact]
    public void RejectsOtherFormatsAndNewerSchemas()
    {
        Assert.Throws<System.IO.InvalidDataException>(() => ReplayRecording.FromJson("{\"format\":\"rhythmhint-fingering\"}"));
        Assert.Throws<System.IO.InvalidDataException>(() => ReplayRecording.FromJson("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":99}"));
    }
}
