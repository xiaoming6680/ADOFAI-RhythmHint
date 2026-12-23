using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

// TakeProblems 会一次取走所有目录的问题。和 ReplaySessionTests 顺序执行，避免互相取走记录。
[Collection(nameof(ReplayLibrary))]
public sealed class ReplayLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rhythmhint-replay-tests-" + Guid.NewGuid().ToString("N"));

    public ReplayLibraryTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true); // 有的测试自己删掉了文件夹
        }
    }

    private static ReplayRecording Recording(string title, string level, DateTime at, string result = "died") => new()
    {
        ModVersion = "2.0.0",
        LevelPath = level,
        LevelHash = "hash",
        Title = title,
        RecordedAt = at,
        StartFloor = 3,
        Speed = 1.2,
        Result = result,
        EndFloor = 51,
        EndT = 42.5,
        FloorCount = 101,
        Accuracy = 0.9876,
        SongLength = 120,
        Keys = new List<ReplayKey> { new() { T = 1, Down = true, Key = 30, Label = "A" }, new() { T = 1.1, Down = false, Key = 30, Label = "A" } },
        Hits = new List<ReplayHit> { new() { Floor = 4, T = 1, Ms = -3, Margin = "Perfect", Advanced = true, KeyIndex = 0 } },
    };

    private string Save(ReplayRecording r)
    {
        var path = Path.Combine(_folder, ReplayLibrary.FileName(r));
        r.Save(path);
        return path;
    }

    [Fact]
    public void SameSecondAttemptsKeepAllFilesAndUseTheActualRecordingOrder()
    {
        var at = new DateTime(2026, 12, 9, 10, 20, 30, DateTimeKind.Local);
        var first = Recording("Same", "a", at);
        first.Keep = true;
        var one = ReplayLibrary.SaveRun(_folder, first);
        var two = ReplayLibrary.SaveRun(_folder, Recording("Same", "a", at.AddMilliseconds(500)));
        var three = ReplayLibrary.SaveRun(_folder, Recording("Same", "a", at.AddMilliseconds(750), "won"));
        Assert.Equal(new[] { three, two, one }, ReplayLibrary.List(_folder).Select(r => r.Path));
        Assert.True(ReplayLibrary.Load(one).Keep);
        Assert.Equal(three, ReplayLibrary.Latest(_folder, "a")!.Path);
        Assert.Equal("won", ReplayLibrary.Load(three).Result);
        Assert.Empty(ReplayLibrary.List(_folder, 0));
    }

    [Fact]
    public void ParallelSavesNeverShareATemporaryFileOrOverwriteAnAttempt()
    {
        var at = new DateTime(2026, 12, 9, 10, 20, 30, DateTimeKind.Local);
        var files = new string[12];
        Parallel.For(0, files.Length, i => files[i] = ReplayLibrary.SaveRun(_folder, Recording("Same", "a", at.AddMilliseconds(i))));
        Assert.Equal(files.Length, files.Distinct().Count());
        Assert.Equal(files.Reverse(), ReplayLibrary.List(_folder).Select(r => r.Path));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void KeepChangesOnlyTheFlagAndKeepsOldInputAndUnknownFields()
    {
        var path = Path.Combine(_folder, "legacy.json");
        const string text = """
            {"format":"rhythmhint-replay","schemaVersion":1,"levelPath":"a","recordedAt":"2026-12-09T09:00:00",
             "title":"2026-12-19T08:00:00Z","floorCount":12,"result":"quit","future":{"color":"blue"},
             "keys":[{"t":1,"label":"Escape","extra":"value"}],"hits":[]}
            """;
        File.WriteAllText(path, text);
        Assert.True(ReplayLibrary.SetKeep(path, true));
        var saved = File.ReadAllText(path);
        Assert.Contains("\"color\":\"blue\"", saved);
        Assert.Contains("\"extra\":\"value\"", saved);
        Assert.Contains("Escape", saved);
        Assert.True(ReplayLibrary.Summary(path)!.Keep);
        Assert.Equal("2026-12-19T08:00:00Z", ReplayLibrary.Summary(path)!.Title);
        Assert.Empty(ReplayLibrary.Load(path).Keys);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"keys\":[null]}")]
    [InlineData("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"hits\":[null]}")]
    [InlineData("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"hits\":[{\"t\":\"NaN\"}]}")]
    [InlineData("{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"speed\":\"Infinity\"}")]
    public void KeepRejectsUnrelatedAndBrokenFilesWithoutChangingThem(string text)
    {
        var path = Path.Combine(_folder, "bad.json");
        File.WriteAllText(path, text);
        Assert.False(ReplayLibrary.SetKeep(path, true));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Throws<InvalidDataException>(() => ReplayLibrary.Load(path));
    }

    [Fact]
    public void TemporaryReadLockDoesNotPermanentlyHideAReplay()
    {
        var path = Save(Recording("X", "a", DateTime.Now));
        Directory.SetLastWriteTimeUtc(_folder, DateTime.UtcNow.AddMinutes(-5));
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Empty(ReplayLibrary.List(_folder));
        }
        Assert.Single(ReplayLibrary.List(_folder));
    }

    [Fact]
    public void ALongTitleCannotLeaveHalfAnEmojiInTheReplayPath()
    {
        var r = Recording(new string('a', 59) + "🌟X", "a", DateTime.Now);
        Assert.DoesNotContain('\ud83c', ReplayLibrary.FileName(r));
        Assert.True(File.Exists(ReplayLibrary.SaveRun(_folder, r)));
    }

    [Fact]
    public void SummaryReadsEveryHeaderFieldWithoutKeysAndHits()
    {
        var at = new DateTime(2026, 12, 9, 10, 20, 30, DateTimeKind.Local);
        var path = Save(Recording("Artist - Song", @"C:\levels\a\main.adofai", at));

        var s = ReplayLibrary.Summary(path);

        Assert.NotNull(s);
        Assert.Equal(path, s!.Path);
        Assert.Equal("2.0.0", s.ModVersion);
        Assert.Equal(@"C:\levels\a\main.adofai", s.LevelPath);
        Assert.Equal("Artist - Song", s.Title);
        Assert.Equal(at, s.RecordedAt);
        Assert.Equal(3, s.StartFloor);
        Assert.Equal(1.2, s.Speed);
        Assert.True(s.Died);
        Assert.False(s.Won);
        Assert.Equal(51, s.EndFloor);
        Assert.Equal(42.5, s.EndT);
        Assert.Equal(0.9876, s.Accuracy);
        Assert.Equal(120, s.SongLength);
        Assert.Equal(0.51, s.Progress, 6);
        Assert.Equal(0.03, s.StartProgress, 6); // 从第 3 块开始
    }

    [Fact]
    public void ListIsNewestFirstAndFiltersByLevel()
    {
        Save(Recording("A", @"C:\l\a.adofai", new DateTime(2026, 12, 9, 10, 0, 0)));
        Save(Recording("B", @"C:\l\b.adofai", new DateTime(2026, 12, 9, 11, 0, 0)));
        Save(Recording("A", @"C:\L\A.adofai", new DateTime(2026, 12, 9, 12, 0, 0), "won"));

        var all = ReplayLibrary.List(_folder);
        var a = ReplayLibrary.List(_folder, levelPath: @"c:\l\a.adofai");

        Assert.Equal(new[] { 12, 11, 10 }, all.Select(s => s.RecordedAt.Hour));
        Assert.Equal(new[] { 12, 10 }, a.Select(s => s.RecordedAt.Hour));
        Assert.True(ReplayLibrary.Latest(_folder, @"C:\l\a.adofai")!.Won);
        Assert.Single(ReplayLibrary.List(_folder, 1));
    }

    [Fact]
    public void ListNoticesAddedDeletedAndRewrittenFiles()
    {
        // 文件夹列表按文件夹的修改时间缓存：增删文件后要重新列，改了内容（保留标记）要读到新的
        var first = Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        Assert.Single(ReplayLibrary.List(_folder));

        var second = Save(Recording("B", "b", new DateTime(2026, 12, 9, 11, 0, 0)));
        Assert.Equal(new[] { "B", "A" }, ReplayLibrary.List(_folder).Select(s => s.Title));

        Assert.True(ReplayLibrary.SetKeep(second, true));
        Assert.True(ReplayLibrary.List(_folder)[0].Keep);

        File.Delete(first);
        Assert.Equal(new[] { "B" }, ReplayLibrary.List(_folder).Select(s => s.Title));
    }

    [Fact]
    public void SkipsFilesThatAreNotReplaysOrFromNewerVersions()
    {
        Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        File.WriteAllText(Path.Combine(_folder, "20261209-110000 other.json"), "{\"format\":\"rhythmhint-fingering\",\"schemaVersion\":1}");
        File.WriteAllText(Path.Combine(_folder, "20261209-120000 newer.json"), "{\"format\":\"rhythmhint-replay\",\"schemaVersion\":99,\"title\":\"X\"}");
        File.WriteAllText(Path.Combine(_folder, "20261209-130000 broken.json"), "{\"format\":\"rhythmhint-rep");

        var list = ReplayLibrary.List(_folder);

        Assert.Single(list);
        Assert.Equal("A", list[0].Title);
    }

    [Fact]
    public void WarmReadsTheLibraryAndToleratesAMissingFolder()
    {
        Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));

        ReplayLibrary.Warm(_folder);
        ReplayLibrary.Warm(Path.Combine(_folder, "none"));

        Assert.Single(ReplayLibrary.List(_folder));
    }

    [Theory]
    [InlineData("Artist", "Song", "Artist - Song")]
    [InlineData("", "CE-TX Dramatic Entrance!", "CE-TX Dramatic Entrance!")]
    [InlineData("  ", "Song", "Song")]
    [InlineData("Artist", "", "Artist")]
    public void JoinTitleSkipsTheEmptySide(string artist, string song, string expected) => Assert.Equal(expected, ReplayRecording.JoinTitle(artist, song));

    [Theory]
    [InlineData(" - CE-TX Dramatic Entrance!", "CE-TX Dramatic Entrance!")]
    [InlineData("Artist - ", "Artist")]
    [InlineData("Artist - Song", "Artist - Song")]
    [InlineData("", "")]
    [InlineData("<size=65>linear ring - deleted</size>", "linear ring - deleted")] // 2026-12-09 用户截图
    [InlineData("<color=#FF8800>Artist</color> - <b>Song</b>", "Artist - Song")]
    [InlineData(" - <size=65>Song</size>", "Song")]
    public void CleanTitleDropsTheDanglingDash(string title, string expected)
    {
        Assert.Equal(expected, ReplayRecording.CleanTitle(title));
        Assert.Equal(expected, new ReplaySummary { Title = title }.DisplayTitle);
    }

    [Fact]
    public void FileNameLeavesOutRichTextTags()
    {
        var recording = new ReplayRecording { Title = "<size=65>linear ring - deleted</size>", RecordedAt = new DateTime(2026, 12, 10, 4, 59, 42) };
        Assert.Equal("20261210-045942 linear ring - deleted.json", ReplayLibrary.FileName(recording));
    }

    [Fact]
    public void SummaryOfARecordingMatchesTheSummaryReadFromItsFile()
    {
        var recording = Recording(" - Song", "a", new DateTime(2026, 12, 9, 10, 0, 0));
        recording.StartFloor = 3;
        var path = Path.Combine(_folder, ReplayLibrary.FileName(recording));
        File.WriteAllText(path, recording.ToJson());
        var read = ReplayLibrary.Summary(path)!;
        var made = ReplaySummary.Of(recording);
        Assert.Equal(read.LevelPath, made.LevelPath);
        Assert.Equal(read.DisplayTitle, made.DisplayTitle);
        Assert.Equal(read.StartFloor, made.StartFloor);
        Assert.Equal(read.Result, made.Result);
        Assert.Equal(read.EndFloor, made.EndFloor);
        Assert.Equal(read.FloorCount, made.FloorCount);
        Assert.Equal(read.Progress, made.Progress, 6);
        Assert.Equal(read.StartProgress, made.StartProgress, 6);
        Assert.Equal(string.Empty, made.Path); // 没有文件
    }

    [Fact]
    public void KeepIsReadIntoTheSummaryAndSetKeepRewritesTheFile()
    {
        var path = Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        Assert.False(ReplayLibrary.Summary(path)!.Keep);

        Assert.True(ReplayLibrary.SetKeep(path, true));

        Assert.True(ReplayLibrary.Summary(path)!.Keep);
        var loaded = ReplayLibrary.Load(path);
        Assert.True(loaded.Keep);
        Assert.Equal(2, loaded.Keys.Count); // 按键和判定原样留着
        Assert.False(ReplayLibrary.SetKeep(Path.Combine(_folder, "none.json"), true));
    }

    [Fact]
    public void PruneKeepsTheNewestRunsOfThatLevelAndEveryKeptRun()
    {
        var kept = Save(Recording("A", "a", new DateTime(2026, 12, 9, 9, 0, 0)));
        ReplayLibrary.SetKeep(kept, true);
        for (var hour = 10; hour <= 14; hour++)
        {
            Save(Recording("A", "a", new DateTime(2026, 12, 9, hour, 0, 0)));
        }

        var other = Save(Recording("B", "b", new DateTime(2026, 12, 9, 8, 0, 0)));

        Assert.Equal(0, ReplayLibrary.Prune(_folder, "a", 0)); // 0 = 不清理
        Assert.Equal(3, ReplayLibrary.Prune(_folder, "a", 2));

        var left = ReplayLibrary.List(_folder, int.MaxValue, "a");
        Assert.Equal(new[] { 14, 13, 9 }, left.Select(s => s.RecordedAt.Hour));
        Assert.True(File.Exists(other)); // 别的关不动
    }

    [Fact]
    public void TufRangeAndSourceSurviveSavingIndexingAndKeeping()
    {
        var recording = Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0));
        recording.Difficulty = "GQ2 (G9~G12)";
        recording.TufLevelId = 73;
        recording.EstimatedTier = 37;
        var path = Save(recording);
        Assert.True(ReplayLibrary.SetKeep(path, true));
        var summary = ReplayLibrary.Summary(path)!;
        Assert.Equal(recording.TufLevelId, ReplayLibrary.Load(path).TufLevelId);
        Assert.Equal(37, summary.EstimatedTier);
        Assert.Equal(32, summary.Tier);
        Assert.Equal(TufRating.Parse(73, "GQ2"), summary.Official);
        Assert.Equal(summary.Official, ReplaySummary.Of(recording).Official);
        Assert.Equal(summary.Official, ReplayShelf.Group(new[] { summary })[0].Official);
        var local = ReplayShelf.Group(new[] { summary }, "a", 25)[0];
        Assert.Equal(25, local.Tier);
        Assert.Null(local.Official);
        Assert.Null(new ReplaySummary { Difficulty = "P18" }.Official);
    }

    [Fact]
    public void LibraryReratingUpdatesReplayLevelButNotOriginalAttemptsOrCurrentPlay()
    {
        var old = new ReplaySummary { LevelPath = "one", Difficulty = "G16" };
        var original = new ReplaySummary { LevelPath = "two", Difficulty = "P18", TufLevelId = 3, EstimatedTier = 20 };
        var verified = TufRating.Parse(73, "GQ2")!;
        var levels = ReplayShelf.Group(new[] { old, original }, updated: path =>
            path == "one" ? new LevelDifficulty(36, verified) : null);
        var upgraded = levels.Single(l => l.LevelPath == "one");
        Assert.Equal(verified, upgraded.Official);
        Assert.Equal(32, upgraded.Tier);
        Assert.Equal("G16", upgraded.Runs.Single().Difficulty);
        Assert.Null(old.Official);
        Assert.Equal("P18", levels.Single(l => l.LevelPath == "two").Official?.Code);
        var local = ReplayShelf.Group(new[] { original }, updated: _ => new LevelDifficulty(20)).Single();
        Assert.Null(local.Official);
        Assert.Equal(20, local.Tier);
        var current = ReplayShelf.Group(new[] { old }, "one", 22, updated: _ => new LevelDifficulty(36, verified)).Single();
        Assert.True(current.Current);
        Assert.Equal(22, current.Tier);
        Assert.Null(current.Official);
    }

    [Fact]
    public void DifficultyIsReadIntoTheSummaryAndOldFilesHaveNone()
    {
        var recording = Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0));
        recording.Difficulty = "U4";
        var path = Save(recording);
        var old = Path.Combine(_folder, "20261209-090000 old.json");
        File.WriteAllText(old, "{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"levelPath\":\"a\",\"recordedAt\":\"2026-12-09T09:00:00\",\"keys\":[],\"hits\":[]}");

        Assert.Equal("U4", ReplayLibrary.Summary(path)!.Difficulty);
        Assert.Equal(DifficultyTiers.Parse("U4"), ReplayLibrary.Summary(path)!.Tier);
        Assert.Equal("U4", ReplaySummary.Of(recording).Difficulty);
        Assert.Equal(string.Empty, ReplayLibrary.Summary(old)!.Difficulty);
        Assert.Equal(0, ReplayLibrary.Summary(old)!.Tier);
        Assert.True(ReplayLibrary.SetKeep(path, true));
        Assert.Equal("U4", ReplayLibrary.Load(path).Difficulty); // 改保留标记时不丢
    }

    [Fact]
    public void DisplayTitleIsNotWrittenIntoTheFile()
    {
        var json = Recording(" - Song", "a", new DateTime(2026, 12, 9, 10, 0, 0)).ToJson();
        Assert.DoesNotContain("displayTitle", json);
    }

    [Fact]
    public void MissingFolderIsEmpty() => Assert.Empty(ReplayLibrary.List(Path.Combine(_folder, "none")));

    [Theory]
    [InlineData("\"startFloor\":99999999999")] // 超出 int：OverflowException
    [InlineData("\"endFloor\":123456789012345678901234567890")] // 超出 long，Newtonsoft 读成 BigInteger：InvalidCastException
    [InlineData("\"floorCount\":\"2026-12-09T09:00:00\"")] // 读成日期：InvalidCastException
    [InlineData("\"speed\":\"fast\"")] // FormatException
    [InlineData("\"keep\":\"maybe\"")]
    [InlineData("\"recordedAt\":12")]
    public void AHeaderValueOfTheWrongKindSkipsOnlyThatFile(string bad)
    {
        // 一个坏的回放文件原来能让设置窗口打不开：ReadSummary 里 Convert 抛的 OverflowException、InvalidCastException 没人接（2026-12-14 验收）
        Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        var broken = Path.Combine(_folder, "20261209-110000 broken.json");
        File.WriteAllText(broken, "{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"title\":\"B\"," + bad + ",\"keys\":[],\"hits\":[]}");

        Assert.Null(ReplayLibrary.Summary(broken));
        Assert.Equal(new[] { "A" }, ReplayLibrary.List(_folder).Select(s => s.Title));
    }

    [Fact]
    public void AnUnreadableFileIsReportedOnce()
    {
        var broken = Path.Combine(_folder, "20261209-110000 broken.json");
        File.WriteAllText(broken, "{\"format\":\"rhythmhint-replay\",\"schemaVersion\":1,\"startFloor\":99999999999}");

        ReplayLibrary.List(_folder);
        ReplayLibrary.List(_folder);
        Assert.Null(ReplayLibrary.Summary(broken));

        // 别的测试类也可能同时读坏文件：只看这个文件夹的
        Assert.Single(ReplayLibrary.TakeProblems(), p => p.Contains(broken, StringComparison.Ordinal));
        Assert.DoesNotContain(ReplayLibrary.TakeProblems(), p => p.Contains(broken, StringComparison.Ordinal));
    }

    [Fact]
    public void AFolderDeletedAfterItWasListedIsEmpty()
    {
        Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        Assert.Single(ReplayLibrary.List(_folder));

        Directory.Delete(_folder, true);

        Assert.Empty(ReplayLibrary.List(_folder));
        Assert.Null(ReplayLibrary.Latest(_folder, "a"));
        Assert.Equal(0, ReplayLibrary.Prune(_folder, "a", 1));
    }

    [Fact]
    public void ListReusesTheLastResultWhileTheFolderIsUnchanged()
    {
        // 设置窗口定时列一次回放库：文件夹没变时不再逐个读文件的修改时间（2026-12-14 验收：每次最多 1000 个，都在主线程）
        var path = Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        var settled = DateTime.UtcNow.AddHours(-1); // 文件夹早就改完了（刚改过的几秒内每次都重新列，见 ReplayLibrary.Racy）
        Directory.SetLastWriteTimeUtc(_folder, settled);
        var first = ReplayLibrary.List(_folder, 1000);
        Assert.Equal("A", first[0].Title);

        // 在原处改写文件内容、文件夹的修改时间不变（回放自己保存时总是先写临时文件再换上，文件夹会变）
        File.WriteAllText(path, Recording("Changed", "a", new DateTime(2026, 12, 9, 10, 0, 0)).ToJson());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        Directory.SetLastWriteTimeUtc(_folder, settled);

        Assert.Same(first, ReplayLibrary.List(_folder, 1000));

        Directory.SetLastWriteTimeUtc(_folder, settled.AddMinutes(1)); // 文件夹变了：重新列，改过的文件重新读
        Assert.Equal("Changed", ReplayLibrary.List(_folder, 1000)[0].Title);
    }

    [Fact]
    public void ChangesMadeThroughTheLibraryShowWithoutTheFolderTimeChanging()
    {
        // FAT32、exFAT、同步盘上文件夹的修改时间不可靠：Mod 自己保存、删除、清理、改保留标记后显式作废缓存（2026-12-14 验收）。
        // 这里每次改完都把文件夹的修改时间拨回原样，模拟它不变
        var settled = DateTime.UtcNow.AddHours(-1);
        var a = Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));
        Directory.SetLastWriteTimeUtc(_folder, settled);
        Assert.Single(ReplayLibrary.List(_folder));

        Save(Recording("B", "a", new DateTime(2026, 12, 9, 11, 0, 0)));
        Directory.SetLastWriteTimeUtc(_folder, settled);
        Assert.Single(ReplayLibrary.List(_folder)); // 只靠文件夹的修改时间就看不到新存的
        ReplayLibrary.Invalidate(_folder + Path.DirectorySeparatorChar); // 写法不同的同一个文件夹
        Assert.Equal(new[] { "B", "A" }, ReplayLibrary.List(_folder).Select(s => s.Title));

        Assert.True(ReplayLibrary.SetKeep(a, true)); // 改保留标记：自己作废
        Directory.SetLastWriteTimeUtc(_folder, settled);
        Assert.True(ReplayLibrary.List(_folder).Single(s => s.Title == "A").Keep);

        Save(Recording("C", "a", new DateTime(2026, 12, 9, 9, 0, 0)));
        Directory.SetLastWriteTimeUtc(_folder, settled);
        ReplayLibrary.Invalidate(_folder);
        Assert.Equal(new[] { "B", "A", "C" }, ReplayLibrary.List(_folder).Select(s => s.Title));

        Assert.Equal(1, ReplayLibrary.Prune(_folder, "a", 1)); // 清理：留最近一局 B 和标了保留的 A，删掉 C，自己作废
        Directory.SetLastWriteTimeUtc(_folder, settled);
        Assert.Equal(new[] { "B", "A" }, ReplayLibrary.List(_folder).Select(s => s.Title));
    }

    [Fact]
    public void AnEmptyLevelPathMatchesNoRun()
    {
        // 关卡编辑器里还没保存过的新关卡路径是空串：原来 List(…, "") 会找出别的未保存关卡存下的回放，F7 播错关卡（2026-12-14 验收）
        Save(Recording("A", string.Empty, new DateTime(2026, 12, 9, 10, 0, 0)));
        Save(Recording("B", "b", new DateTime(2026, 12, 9, 11, 0, 0)));

        Assert.Empty(ReplayLibrary.List(_folder, levelPath: string.Empty));
        Assert.Null(ReplayLibrary.Latest(_folder, string.Empty));
        Assert.Equal(2, ReplayLibrary.List(_folder).Count); // 不按关卡筛时照样列出
    }

    [Fact]
    public void LoadRoundTripsKeysAndHits()
    {
        var path = Save(Recording("A", "a", new DateTime(2026, 12, 9, 10, 0, 0)));

        var r = ReplayLibrary.Load(path);

        Assert.Equal(2, r.Keys.Count);
        Assert.Equal("Perfect", r.Hits[0].Margin);
    }

    [Fact]
    public void FileNameDropsInvalidCharactersAndLimitsLength()
    {
        var at = new DateTime(2026, 12, 9, 1, 2, 3);
        Assert.Equal("20261209-010203 A_B _ C.json", ReplayLibrary.FileName(Recording("A/B : C", "a", at)));
        Assert.Equal("20261209-010203.json", ReplayLibrary.FileName(Recording("  ", "a", at)));
        Assert.True(ReplayLibrary.FileName(Recording(new string('x', 200), "a", at)).Length <= "20261209-010203 ".Length + 60 + ".json".Length);
    }
}
