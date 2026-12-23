using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

/// <summary>游戏内手序编辑器的曲库和时间显示：读关卡文件的 settings 和砖块、挑关卡文件、最近编辑、时钟和几分音符。</summary>
public class EditLibraryTests
{
    [Fact]
    public void ReadsSettingsAndCountsAngleData()
    {
        // 游戏写的关卡：angleData 在前、settings 里有尾随逗号和富文本，后面跟着很长的 actions（不该去解析）
        const string text = """
            {
              "angleData": [0, 90, 180, 999, 270, 0.5 ],
              "settings": {
                "version": 13,
                "artist": "<color=#ff0000>Kairo</color>",
                "song": "Crimson Tidal",
                "author": "Lumen",
                "songFilename": "song.ogg",
                "bpm": 182,
                "difficulty": 8,
                "previewImage": "cover.png",
              },
              "actions": [ { "floor": 1, "eventType": "Twirl" }, { "floor": 2, "eventType": "SetSpeed", "note": "{[\"]}" } ],
              // 注释
              "decorations": []
            }
            """;

        var header = LevelHeader.Parse(text);

        Assert.NotNull(header);
        Assert.Equal("Crimson Tidal", header!.Song);
        Assert.Equal("Kairo", header.Artist);
        Assert.Equal("Lumen", header.Charter);
        Assert.Equal("song.ogg", header.SongFile);
        Assert.Equal("cover.png", header.PreviewImage);
        Assert.Equal(182, header.Bpm);
        Assert.Equal(8, header.Difficulty);
        Assert.Equal(6, header.Tiles);
        Assert.Equal(new[] { 0, 90, 180, 999, 270, 0.5 }, header.Angles);
    }

    [Fact]
    public void ReadsOldPathData()
    {
        const string text = """{ "pathData": "RRUL!D", "settings": { "song": "Old", "artist": "A", "bpm": "120" } }""";

        var header = LevelHeader.Parse(text);

        Assert.NotNull(header);
        Assert.Equal(6, header!.Tiles);
        Assert.Equal(120, header.Bpm);
        Assert.Equal(new double[] { 0, 0, 90, 180, 999, 270 }, header.Angles);
    }

    [Fact]
    public void NotALevelGivesNull()
    {
        Assert.Null(LevelHeader.Parse("""{ "format": "rhythmhint-fingering" }"""));
        Assert.Null(LevelHeader.Parse("not json"));
        Assert.Null(LevelHeader.Parse("""{ "settings": { "song": """));
    }

    [Fact]
    public void PicksTheLevelFileLikeTheGame()
    {
        Assert.Equal(@"d\main.adofai", LevelHeader.LevelFile(new[] { @"d\backup.adofai", @"d\main.adofai", @"d\x.adofai" }));
        Assert.Equal(@"d\x.adofai", LevelHeader.LevelFile(new[] { @"d\backup.adofai", @"d\.hidden.adofai", @"d\x.adofai", @"d\song.ogg" }));
        Assert.Equal(@"d\backup.adofai", LevelHeader.LevelFile(new[] { @"d\backup.adofai" }));
        Assert.Null(LevelHeader.LevelFile(new[] { @"d\song.ogg" }));
    }

    [Fact]
    public void PathPointsFollowTheAnglesAndSkipMidspins()
    {
        var points = LevelHeader.PathPoints(new double[] { 0, 90, 999, 180 });

        Assert.Equal(4, points.Count);
        Assert.Equal((0f, 0f), points[0]);
        Assert.Equal(1f, points[1].X, 3);
        Assert.Equal(1f, points[2].Y, 3);
        Assert.Equal(0f, points[3].X, 3);
    }

    [Fact]
    public void BrokenRecentFieldsNeverHideTheNextSongOrConvertATitleIntoADate()
    {
        const string text = """
            {"format":"rhythmhint-editor-recent","levels":[
              {"path":"a","time":9223372036854775807,"artist":{},"song":[]},
              {"path":"b","time":0,"artist":"X","song":"2026-12-19T08:00:00Z"}]}
            """;
        var recent = EditRecent.Parse(text);
        Assert.Equal(DateTimeOffset.MinValue, recent[0].Time);
        Assert.Empty(recent[0].Artist);
        Assert.Equal("2026-12-19T08:00:00Z", recent[1].Song);
        Assert.Equal(DateTimeOffset.UnixEpoch, recent[1].Time);
        Assert.Empty(EditRecent.Parse(text.Replace("\"rhythmhint-editor-recent\"", "[]")));
    }

    [Fact]
    public void RecentListUnavailableForReadingIsNotReplacedAsAnEmptyOne()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("recent-list-").FullName;
        try
        {
            var path = Path.Combine(dir, "recent.json");
            var store = new EditRecent(path);
            var a = new RecentLevel("a", "A", "artist", DateTimeOffset.Now);
            var b = new RecentLevel("b", "B", "artist", DateTimeOffset.Now);
            store.Touch(a);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                Assert.Empty(store.Load());
                Assert.ThrowsAny<IOException>(() => store.Touch(b));
            }
            Assert.Equal("A", Assert.Single(store.Load()).Song);
            Assert.Equal(new[] { "B", "A" }, store.Touch(b).Select(r => r.Song));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RecentLevelsKeepNewestFirstWithoutDuplicates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rh-recent-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new EditRecent(Path.Combine(dir, "recent.json"));
            var t = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
            store.Touch(new RecentLevel(@"C:\a\main.adofai", "A", "x", t));
            store.Touch(new RecentLevel(@"C:\b\main.adofai", "B", "y", t.AddMinutes(1)));
            var list = store.Touch(new RecentLevel(@"c:\A\MAIN.adofai", "A2", "x", t.AddMinutes(2)));

            Assert.Equal(new[] { "A2", "B" }, list.Select(r => r.Song));
            Assert.Equal(list, store.Load());
            Assert.Empty(EditRecent.Parse("{ broken"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void ClockAndShortTimes()
    {
        Assert.Equal("01:49.002", EditTimeline.Clock(109.002));
        Assert.Equal("00:00.000", EditTimeline.Clock(-3));
        Assert.Equal("3:41", EditTimeline.Short(221.2));
    }

    [Theory]
    [InlineData(59.96, "1:00.0", "0:59.960")]
    [InlineData(119.9996, "2:00.0", "2:00.000")]
    [InlineData(120.1234, "2:00.1", "2:00.123")]
    [InlineData(-0.1, "0:00.0", "0:00.000")]
    public void ReplayTimesRoundBeforeSplittingMinutes(double time, string playing, string paused)
    {
        Assert.Equal(playing, EditTimeline.ReplayClock(time, false));
        Assert.Equal(paused, EditTimeline.ReplayClock(time, true));
    }

    [Fact]
    public void LongChartLookupUsesTheSameMeasuresAsTheBeatRuler()
    {
        var beats = Enumerable.Range(0, 200000).Select(i => new BeatLine(i * 0.125, i % 7 == 5)).ToArray();
        var index = EditTimeline.MeasureNumbers(beats);
        foreach (var time in new[] { -1, 0, 0.625, 0.7499999, 3.5, 499.9, 24999.875, 30000 })
            Assert.Equal(EditTimeline.Position(beats, time), EditTimeline.Position(beats, time, index));
        Assert.Equal((1, 1), EditTimeline.Position(beats, 0, index));
        Assert.Equal((2, 1), EditTimeline.Position(beats, 0.625, index));
        Assert.Equal((0, 0), EditTimeline.Position(Array.Empty<BeatLine>(), 0, Array.Empty<int>()));
    }

    [Fact]
    public void MeasureAndBeatCountFromTheLastMeasureLine()
    {
        var beats = new List<BeatLine>
        {
            new(0, true), new(0.5, false), new(1, false), new(1.5, false), new(2, true), new(2.5, false),
        };

        Assert.Equal((0, 0), EditTimeline.Position(beats, -0.1));
        Assert.Equal((1, 1), EditTimeline.Position(beats, 0.2));
        Assert.Equal((1, 4), EditTimeline.Position(beats, 1.9));
        Assert.Equal((2, 2), EditTimeline.Position(beats, 2.5));
        Assert.Equal(0.5, EditTimeline.BeatLength(beats, 1.2), 6);
    }

    [Theory]
    [InlineData(0.25, 0.5, "1/8")]
    [InlineData(0.5, 0.5, "1/4")]
    [InlineData(0.1666, 0.5, "1/12")]
    [InlineData(0.0625, 0.5, "1/32")]
    [InlineData(0.2, 0.5, "")]
    [InlineData(0.25, 0, "")]
    public void GapAsFraction(double gap, double beat, string expected) => Assert.Equal(expected, EditTimeline.Fraction(gap, beat));
}
