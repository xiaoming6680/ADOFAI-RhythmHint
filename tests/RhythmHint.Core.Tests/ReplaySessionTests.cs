using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

/// <summary>一次游玩的多次尝试怎么归组（整段观看）：录制时标记、旧回放按证据推断、清理时不截断。</summary>
[Collection(nameof(ReplayLibrary))]
public sealed class ReplaySessionTests : IDisposable
{
    private const string Level = @"C:\levels\a\main.adofai";
    private static readonly DateTime Noon = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Local);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rhythmhint-session-tests-" + Guid.NewGuid().ToString("N"));

    public ReplaySessionTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>从 Noon 起第 at 秒开始、打了 seconds 秒的一局。</summary>
    internal static ReplayRecording Run(double at, double seconds, string result = "died", int start = 0, int end = 50, string level = Level) => new()
    {
        LevelPath = level,
        LevelHash = "hash",
        Title = "Song",
        RecordedAt = Noon.AddSeconds(at),
        StartFloor = start,
        EndFloor = end,
        EndT = 10 + seconds,
        Result = result,
        FloorCount = 101,
        SongLength = 120,
        AsyncInput = true,
        Keys = new List<ReplayKey> { new() { T = 10, Down = true, Key = 30, Label = "A" } },
        Hits = new List<ReplayHit> { new() { Floor = start + 1, T = 10, Margin = "Perfect", Advanced = true, KeyIndex = 0 } },
    };

    private static ReplaySummary Old(double at, double seconds, string result = "died", int start = 0, int end = 50, string level = Level, double speed = 1, int floors = 101)
    {
        var summary = ReplaySummary.Of(Run(at, seconds, result, start, end, level));
        summary.Path = $@"C:\replays\{at:0000.0}.json";
        summary.Speed = speed;
        summary.FloorCount = floors;
        return summary;
    }

    private static int[] Sizes(IEnumerable<ReplaySummary> runs) => ReplaySessions.Group(runs).Select(s => s.Attempts.Count).ToArray();

    // ---------- 录制时标记 ----------

    [Fact]
    public void DeathsAndRestartsShareOneSessionUntilTheLevelIsCleared()
    {
        var tracker = new ReplaySessionTracker();
        var runs = new[] { Run(0, 20), Run(25, 5, "quit"), Run(40, 30, start: 20), Run(80, 60, "won", start: 40, end: 100), Run(200, 10) };

        foreach (var run in runs)
        {
            tracker.Assign(run);
        }

        Assert.Equal(new[] { 1, 2, 3, 4, 1 }, runs.Select(r => r.Attempt)); // 通关后再打是新的一次
        Assert.Single(runs.Take(4).Select(r => r.Session).Distinct());
        Assert.NotEqual(runs[0].Session, runs[4].Session);
        Assert.All(runs, r => Assert.NotEmpty(r.Session));
    }

    [Fact]
    public void LeavingTheLevelEndsTheSession()
    {
        var tracker = new ReplaySessionTracker();
        var before = Run(0, 20);
        var after = Run(30, 20);

        Assert.True(tracker.Ended);
        tracker.Assign(before);
        Assert.False(tracker.Ended);
        Assert.Equal(1, tracker.Attempts);
        tracker.Leave();
        Assert.Equal(0, tracker.Attempts);
        tracker.Assign(after);

        Assert.NotEqual(before.Session, after.Session);
        Assert.Equal(1, after.Attempt);
    }

    [Fact]
    public void AnotherLevelOrAChangedChartStartsANewSession()
    {
        var tracker = new ReplaySessionTracker();
        var first = Run(0, 20);
        var other = Run(30, 20, level: @"C:\levels\b\main.adofai");
        var edited = Run(60, 20, level: other.LevelPath);
        edited.FloorCount = 120; // 暂停菜单重开会重新读关卡文件：谱师刚改过
        var longer = Run(90, 20, level: other.LevelPath);
        longer.FloorCount = 120;
        longer.SongLength = 121;

        foreach (var run in new[] { first, other, edited, longer })
        {
            tracker.Assign(run);
        }

        Assert.Equal(4, new[] { first, other, edited, longer }.Select(r => r.Session).Distinct().Count());
        Assert.All(new[] { other, edited, longer }, r => Assert.Equal(1, r.Attempt));
    }

    [Fact]
    public void UnsavedLevelsInTheEditorAreTheSameOnlyWhenTheirHashMatches()
    {
        var tracker = new ReplaySessionTracker();
        var a = Run(0, 5, level: string.Empty);
        var b = Run(10, 5, level: string.Empty);
        var c = Run(20, 5, level: string.Empty);
        c.LevelHash = string.Empty;

        tracker.Assign(a);
        tracker.Assign(b);
        tracker.Assign(c);

        Assert.Equal(a.Session, b.Session);
        Assert.NotEqual(b.Session, c.Session);
    }

    [Fact]
    public void SessionFieldsRoundTripAndOldFilesHaveNone()
    {
        var run = Run(0, 20);
        new ReplaySessionTracker().Assign(run);
        var path = Path.Combine(_folder, "a.json");
        run.Save(path);

        var summary = ReplayLibrary.Summary(path)!;
        Assert.Equal(run.Session, summary.Session);
        Assert.Equal(1, summary.Attempt);
        Assert.Equal(10, summary.FirstKeyT);
        Assert.Equal(20, summary.PlaySeconds, 6);
        Assert.Equal(new FileInfo(path).Length, summary.Size);
        Assert.Equal(run.Session, ReplayLibrary.Load(path).Session);
        Assert.True(ReplayLibrary.SetKeep(path, true));
        Assert.Equal(run.Session, ReplayLibrary.Summary(path)!.Session); // 改保留标记时不丢

        // 2.0.0 写的文件没有这两个字段：读成没有标记，不是读不了
        var old = ReplayRecording.FromJson("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"keys\":[],\"hits\":[]}");
        Assert.Equal(string.Empty, old.Session);
        Assert.Equal(0, old.Attempt);
        Assert.Equal(1, run.SchemaVersion); // 只加字段，不升版本：2.0.0 照样读得了新文件
    }

    // ---------- 归组 ----------

    [Fact]
    public void MarkedRunsGroupByTheirSessionInPlayOrder()
    {
        var tracker = new ReplaySessionTracker();
        var runs = new List<ReplaySummary>();
        for (var i = 0; i < 6; i++)
        {
            var run = Run(i * 1000, 20); // 隔得再久（看回放、暂停）也是同一次
            tracker.Assign(run);
            runs.Add(ReplaySummary.Of(run));
        }

        runs[3].RecordedAt = Noon.AddSeconds(-500); // 打到一半改过系统时间：按序号排
        runs.Reverse();

        var session = Assert.Single(ReplaySessions.Group(runs));
        Assert.True(session.Recorded);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, session.Attempts.Select(a => a.Attempt));
        Assert.Equal(120, session.PlaySeconds, 6);
        Assert.Equal(0, session.Missing);
        Assert.True(session.Watchable);
    }

    [Fact]
    public void DeletedAttemptsKeepTheOriginalNumbers()
    {
        var tracker = new ReplaySessionTracker();
        var runs = Enumerable.Range(0, 5).Select(i => Run(i * 30, 20)).ToList();
        runs.ForEach(tracker.Assign);
        var left = new[] { runs[0], runs[3], runs[4] }.Select(ReplaySummary.Of).ToList();

        var session = Assert.Single(ReplaySessions.Group(left));
        Assert.Equal(5, session.Total);
        Assert.Equal(2, session.Missing);
        Assert.Equal(new[] { 1, 4, 5 }, Enumerable.Range(0, 3).Select(session.NumberOf));
    }

    [Fact]
    public void ACopiedFileCountsOnceAndStillFindsItsSession()
    {
        var tracker = new ReplaySessionTracker();
        var runs = Enumerable.Range(0, 3).Select(i => Run(i * 30, 20)).ToList();
        runs.ForEach(tracker.Assign);
        var summaries = runs.Select(ReplaySummary.Of).ToList();
        summaries.ForEach(s => s.Path = @"C:\replays\" + s.Attempt + ".json");
        var copy = ReplaySummary.Of(runs[1]);
        copy.Path = @"C:\replays\2 - copy.json";
        summaries.Add(copy);

        var sessions = ReplaySessions.Group(summaries);
        var session = Assert.Single(sessions);
        Assert.Equal(3, session.Attempts.Count);
        Assert.Same(session, ReplaySessions.Find(sessions, copy));
        Assert.Equal(1, session.IndexOf(copy));
    }

    [Fact]
    public void AKeptCopyIsShownForTheAttemptInEitherFileOrder()
    {
        var run = Run(0, 12);
        new ReplaySessionTracker().Assign(run);
        var original = ReplaySummary.Of(run);
        var copy = ReplaySummary.Of(run);
        original.Path = "original.json";
        copy.Path = "copy.json";
        copy.Keep = true;
        foreach (var pair in new[] { new[] { original, copy }, new[] { copy, original } })
        {
            var group = Assert.Single(ReplaySessions.Group(pair));
            Assert.Same(copy, Assert.Single(group.Attempts));
            Assert.Equal(0, group.IndexOf(original));
        }
        Assert.False(original.Keep);
    }

    [Fact]
    public void TheRunStillInMemoryIsFoundByItsNumber()
    {
        var tracker = new ReplaySessionTracker();
        var first = Run(0, 20);
        var last = Run(30, 20, "won", end: 100);
        tracker.Assign(first);
        tracker.Assign(last);
        var saved = ReplaySummary.Of(first);
        saved.Path = @"C:\replays\1.json";

        var sessions = ReplaySessions.Group(new[] { saved, ReplaySummary.Of(last) }); // 最后一局还在后台写文件
        var session = ReplaySessions.Find(sessions, ReplaySummary.Of(last));
        Assert.NotNull(session);
        Assert.Equal(1, session!.IndexOf(ReplaySummary.Of(last)));
    }

    // ---------- 旧回放 ----------

    [Fact]
    public void OldRunsContinuedFromACheckpointBelongTogether()
    {
        // 2026-12-14 本机真实回放的节奏：死亡后从检查点继续，中间有一次隔了 37 秒（暂停过），最后通关
        var runs = new[]
        {
            Old(0, 1, end: 2), Old(5.6, 55.6, end: 520), Old(68.5, 32.9, start: 347, end: 681), Old(103.7, 35.2, start: 643, end: 979),
            Old(175.7, 31, "died-overload", 771, 1254), Old(219.3, 18.7, start: 1103, end: 1388), Old(239.8, 21.3, "won", 1103, 1443),
            Old(293, 6, end: 91),
        };
        foreach (var run in runs)
        {
            run.FloorCount = 1444;
        }

        var sessions = ReplaySessions.Group(runs);
        Assert.Equal(new[] { 7, 1 }, sessions.Select(s => s.Attempts.Count)); // 通关之后是新的一次
        Assert.False(sessions[0].Recorded);
        Assert.Equal(3, sessions[0].NumberOf(2));
        Assert.Equal(0, sessions[0].Missing); // 旧回放不知道删没删过，不乱报
    }

    [Fact]
    public void OldRunsThatAreNotClearlyTheSamePlayStayApart()
    {
        Assert.Equal(new[] { 2 }, Sizes(new[] { Old(0, 20), Old(24, 20) })); // 4 秒后从头重来
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20), Old(50, 20) })); // 隔了 30 秒从头：可能退出过
        Assert.Equal(new[] { 2 }, Sizes(new[] { Old(0, 20), Old(80, 20, start: 30) })); // 隔了 60 秒，从检查点继续
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20), Old(300, 20, start: 30) })); // 隔得太久
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20, end: 25), Old(24, 20, start: 30) })); // 起点没打到过
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20, "won"), Old(24, 20) })); // 通关过
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20), Old(24, 20, speed: 1.1) })); // 换了倍速
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20), Old(24, 20, floors: 120) })); // 谱面不同
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20), Old(10, 20) })); // 时间叠在一起：别处拷来的
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20, floors: 0), Old(24, 20, floors: 0) })); // 没录到谱面信息
        Assert.Equal(new[] { 1, 1, 1 }, Sizes(new[] { Old(0, 20), Old(22, 2, level: @"C:\b.adofai"), Old(26, 20, start: 30) })); // 中间去打了别的关
    }

    [Fact]
    public void OfficialLevelsMayResumeAfterLeavingSoOnlyAQuickRestartCounts()
    {
        // 官方关卡会存「继续」进度，离开再进来也能从检查点开始
        Assert.Equal(new[] { 1, 1 }, Sizes(new[] { Old(0, 20, level: "CETX-X"), Old(80, 20, start: 30, level: "CETX-X") }));
        Assert.Equal(new[] { 2 }, Sizes(new[] { Old(0, 20, level: "CETX-X"), Old(25, 20, start: 30, level: "CETX-X") }));
    }

    [Fact]
    public void MarkedAndOldRunsNeverMix()
    {
        var marked = Run(24, 20);
        new ReplaySessionTracker().Assign(marked);

        Assert.Equal(new[] { 1, 1, 1 }, Sizes(new[] { Old(0, 20), ReplaySummary.Of(marked), Old(48, 20) }));
    }

    [Fact]
    public void ACopyOfAnOldRunDoesNotBreakItsSession()
    {
        var copy = Old(0, 20);
        copy.Path = @"C:\replays\copy.json";

        Assert.Equal(new[] { 2 }, Sizes(new[] { Old(0, 20), copy, Old(24, 20) }));
    }

    [Fact]
    public void EmptyLibraryHasNoSessions() => Assert.Empty(ReplaySessions.Group(Array.Empty<ReplaySummary>()));

    // ---------- 清理 ----------

    private List<ReplayRecording> SaveSession(double from, int attempts, bool won = true)
    {
        var tracker = new ReplaySessionTracker();
        var runs = new List<ReplayRecording>();
        for (var i = 0; i < attempts; i++)
        {
            var run = Run(from + (i * 30), 20, won && i == attempts - 1 ? "won" : "died");
            tracker.Assign(run);
            run.Save(Path.Combine(_folder, ReplayLibrary.FileName(run)));
            runs.Add(run);
        }

        ReplayLibrary.Invalidate(_folder);
        return runs;
    }

    private int[] SessionsLeft() => ReplaySessions.Group(ReplayLibrary.List(_folder, int.MaxValue)).Select(s => s.Attempts.Count).ToArray();

    [Fact]
    public void PruneNeverCutsTheSessionBeingPlayed()
    {
        SaveSession(0, 45); // 死了 44 次才通关，比每关保留的 20 局多

        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 20));
        Assert.Equal(new[] { 45 }, SessionsLeft());
    }

    [Fact]
    public void PruneDropsOlderSessionsWholeOnceTheNewerOnesFillTheLimit()
    {
        SaveSession(0, 8);
        SaveSession(10000, 30);
        SaveSession(20000, 5);

        // 最近 20 局 = 第三次的 5 局 + 第二次的 15 局：第二次整组留下，第一次整组删掉
        Assert.Equal(8, ReplayLibrary.Prune(_folder, Level, 20));
        Assert.Equal(new[] { 30, 5 }, SessionsLeft());

        SaveSession(30000, 20); // 又打了 20 局：前两次都满了
        Assert.Equal(35, ReplayLibrary.Prune(_folder, Level, 20));
        Assert.Equal(new[] { 20 }, SessionsLeft());
    }

    [Fact]
    public void CleanupRechecksCachedRunsBeforeDeletingAnOlderSession()
    {
        var old = SaveSession(0, 6);
        SaveSession(20000, 3);
        var path = Path.Combine(_folder, ReplayLibrary.FileName(old[2]));
        var stamp = File.GetLastWriteTimeUtc(path);
        Assert.Equal(9, ReplayLibrary.List(_folder).Count);
        // 另一份安装或同步软件更新保留标记，但时间戳没有变化。
        old[2].Keep = true;
        File.WriteAllText(path, old[2].ToJson());
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 3));
        Assert.True(ReplayLibrary.Load(path).Keep);
        Assert.Equal(new[] { 6, 3 }, SessionsLeft());
    }

    [Fact]
    public void AKeptCopyProtectsTheOtherAttemptsEvenWhenAnUnmarkedCopyIsListedFirst()
    {
        var old = SaveSession(0, 6);
        var kept = old[2];
        kept.Keep = true;
        kept.Save(Path.Combine(_folder, "000-copy.json"));
        SaveSession(20000, 3);
        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 3));
        Assert.Equal(new[] { 6, 3 }, SessionsLeft());
    }

    [Fact]
    public void ALockedKeepFlagMustNotSplitItsSessionDuringAutomaticCleanup()
    {
        var group = SaveSession(0, 6);
        var kept = Path.Combine(_folder, ReplayLibrary.FileName(group[5]));
        Assert.True(ReplayLibrary.SetKeep(kept, true));
        SaveSession(20000, 3);
        using (File.Open(kept, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 3));
        Assert.Equal(new[] { 6, 3 }, SessionsLeft());
        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 3));
    }

    [Fact]
    public void AttemptsAtTheSameTimestampStillHaveDistinctIdentities()
    {
        var a = ReplaySummary.Of(Run(1, 1));
        var b = ReplaySummary.Of(Run(1, 1));
        a.Session = b.Session = "session";
        a.Attempt = 1;
        b.Attempt = 2;
        var session = Assert.Single(ReplaySessions.Group(new[] { a }));
        Assert.Equal(-1, session.IndexOf(b));
        b.Attempt = 1;
        Assert.Equal(0, session.IndexOf(b));
    }

    [Fact]
    public void PruneKeepsTheWholeSessionOfAKeptRun()
    {
        var kept = SaveSession(0, 6);
        ReplayLibrary.SetKeep(Path.Combine(_folder, ReplayLibrary.FileName(kept[5])), true);
        SaveSession(10000, 4);
        SaveSession(20000, 3);

        Assert.Equal(4, ReplayLibrary.Prune(_folder, Level, 3));
        Assert.Equal(new[] { 6, 3 }, SessionsLeft());
    }

    [Fact]
    public void PruneStopsExtendingOlderSessionsOverTheSizeBudget()
    {
        SaveSession(0, 30);
        SaveSession(20000, 5);

        // 上限放不下整组：旧的那一次退回按局数留（20 局里的 15 局），最近一次不受影响
        Assert.Equal(15, ReplayLibrary.Prune(_folder, Level, 20, budget: 1));
        Assert.Equal(new[] { 15, 5 }, SessionsLeft());
        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 20, budget: 1));
        Assert.Equal(15, ReplaySessions.Group(ReplayLibrary.List(_folder, int.MaxValue))[0].Missing); // 界面照实写缺了几次
    }

    [Fact]
    public void PruneLeavesTheSessionBeingWatchedForLater()
    {
        // 打到一半去看旧的一次游玩：现在这一局先存成中途退出、触发清理，正在看的那一次后面还没读，不能删
        var watched = SaveSession(0, 5).Select(r => Path.Combine(_folder, ReplayLibrary.FileName(r))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SaveSession(10000, 4);
        SaveSession(20000, 3);

        Assert.Equal(4, ReplayLibrary.Prune(_folder, Level, 3, spare: watched));
        Assert.Equal(new[] { 5, 3 }, SessionsLeft());
        Assert.Equal(5, ReplayLibrary.Prune(_folder, Level, 3)); // 看完以后再清理
        Assert.Equal(new[] { 3 }, SessionsLeft());
    }

    [Fact]
    public void PruneDoesNotCutASessionMadeOfOldRunsEither()
    {
        for (var i = 0; i < 10; i++)
        {
            var run = Run(i * 24, 20);
            run.Save(Path.Combine(_folder, ReplayLibrary.FileName(run)));
        }

        ReplayLibrary.Invalidate(_folder);
        Assert.Equal(0, ReplayLibrary.Prune(_folder, Level, 3));
        Assert.Equal(new[] { 10 }, SessionsLeft());
    }

    // ---------- 损坏的文件、概要 ----------

    [Fact]
    public void ATruncatedFileIsSkippedAndCountsAsMissing()
    {
        var runs = SaveSession(0, 4);
        var broken = Path.Combine(_folder, ReplayLibrary.FileName(runs[1]));
        var text = File.ReadAllText(broken);
        File.WriteAllText(broken, text.Substring(0, text.Length - 30)); // 断在判定里：概要那几个值都还在，但整份读不了
        ReplayLibrary.Invalidate(_folder);

        var session = Assert.Single(ReplaySessions.Group(ReplayLibrary.List(_folder, int.MaxValue)));
        Assert.Equal(new[] { 1, 3, 4 }, session.Attempts.Select(a => a.Attempt));
        Assert.Equal(1, session.Missing);
        Assert.Contains(ReplayLibrary.TakeProblems(), p => p.Contains(broken, StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyFileIsSkipped()
    {
        var path = Path.Combine(_folder, "20261216-000000 empty.json");
        File.WriteAllText(path, string.Empty);

        Assert.Null(ReplayLibrary.Summary(path));
        Assert.Empty(ReplayLibrary.List(_folder));
    }

    [Fact]
    public void ValuesWrittenAfterTheKeysAreStillRead()
    {
        // 列概要时平常读到按键就停；前面的值不全（别的工具写的、顺序不同）时照旧读到底
        var path = Path.Combine(_folder, "20261216-000000 order.json");
        File.WriteAllText(path, "{\"keys\":[{\"down\":true,\"t\":3.5},{\"t\":4}],\"hits\":[{\"t\":9}],\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,"
            + "\"title\":\"X\",\"result\":\"won\",\"recordedAt\":\"2026-12-16T00:00:00\",\"endT\":13.5,\"pitch\":2,\"session\":\"s\",\"attempt\":7}\r\n");

        var summary = ReplayLibrary.Summary(path)!;
        Assert.Equal("X", summary.Title);
        Assert.Equal("s", summary.Session);
        Assert.Equal(7, summary.Attempt);
        Assert.Equal(3.5, summary.FirstKeyT);
        Assert.Equal(5, summary.PlaySeconds, 6); // 按 pitch 换成真实时间
    }

    // ---------- 尝试条 ----------

    [Fact]
    public void StripWidthsFollowPlayTimeWithAMinimum()
    {
        var session = ReplaySessions.Group(new[] { Old(0, 100), Old(104, 1), Old(109, 49) })[0];
        var strip = new ReplayStrip(session, 200, 2, 3);

        Assert.Equal(200, strip[2].X + strip[2].Width, 2);
        Assert.True(strip[0].Width > strip[2].Width && strip[2].Width > strip[1].Width);
        Assert.True(strip[1].Width >= 3);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(i, strip.At(strip[i].X + (strip[i].Width / 2)));
        }

        Assert.Equal(-1, strip.At(-1));
        Assert.Equal(-1, strip.At(201));
        Assert.Equal(0, strip.At(0));
        Assert.Equal(2, strip.At(200));
    }

    [Fact]
    public void StripFitsHundredsOfAttempts()
    {
        var tracker = new ReplaySessionTracker();
        var runs = Enumerable.Range(0, 800).Select(i => Run(i * 5, 2)).ToList();
        runs.ForEach(tracker.Assign);
        var strip = new ReplayStrip(ReplaySessions.Group(runs.Select(ReplaySummary.Of))[0], 240, 2, 3);

        Assert.Equal(240, strip[799].X + strip[799].Width, 1);
        Assert.All(Enumerable.Range(0, 800), i => Assert.True(strip[i].Width > 0));
        Assert.Equal(400, strip.At(strip[400].X + (strip[400].Width / 2)));
    }
}
