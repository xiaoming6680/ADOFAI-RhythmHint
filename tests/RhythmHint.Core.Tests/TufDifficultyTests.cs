using Newtonsoft.Json.Linq;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class TufDifficultyTests : IDisposable
{
    private const string Chart = """
        {"settings":{"version":15,"artist":"Private Artist","song":"Unpublished 🌙","bpm":120,"pitch":100},
         "angleData":[0,0,90,90,999,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0],
         "actions":[{"floor":12,"eventType":"Hold","duration":1}]}
        """;
    private const string Row = """
        {"id":71,"tilecount":20,"midspinCount":1,"bpm":120,"diffId":27,"isAnnounced":true,"toRate":false,
         "isHidden":false,"isDeleted":false,"difficulty":{"id":27,"name":"G7","type":"PGU"}}
        """;
    private static string Search(params string[] rows) =>
        new JObject { ["results"] = new JArray(rows.Select(JObject.Parse)), ["hasMore"] = false, ["total"] = rows.Length }.ToString();

    private static string With(string field, JToken value)
    {
        var item = JObject.Parse(Row);
        item[field] = value;
        return item.ToString();
    }

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private string FileName => Path.Combine(_folder, "tuf.tsv");
    private DateTime _now = new(2026, 12, 23, 1, 2, 3, DateTimeKind.Utc);
    private readonly List<string> _urls = new();
    private string _search = Search(Row);
    private string _verification = Chart;
    private TufClient Client() => new(FileName, (url, _, ct) =>
    {
        ct.ThrowIfCancellationRequested();
        _urls.Add(url);
        return Task.FromResult(url.EndsWith("/level.adofai", StringComparison.Ordinal) ? _verification : _search);
    }, () => _now);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("P1", "P1", 1, 1)]
    [InlineData("G12", "G12", 32, 32)]
    [InlineData("U20", "U20", 60, 60)]
    [InlineData("GQ2 (G9~G12)", "GQ2", 29, 32)]
    [InlineData("UQ1 (U5~U8)", "UQ1", 45, 48)]
    [InlineData("P0", "P0", 1, 1)]
    public void OfficialRangeIsNotPresentedAsAnExactTier(string input, string code, int lower, int upper)
    {
        var rating = TufRating.Parse(72, input)!;
        Assert.Equal(code, rating.Code);
        Assert.Equal(input, rating.Name);
        Assert.Equal(lower, rating.TierFor(1));
        Assert.Equal(upper, rating.TierFor(60));
        Assert.Equal((lower + upper) / 2, rating.TierFor((lower + upper) / 2));
        Assert.Equal(rating, TufRating.Parse(72, rating.Code));
    }

    [Theory]
    [InlineData("P21")]
    [InlineData("P01")]
    [InlineData("GQ2 (U9~U12)")]
    [InlineData("UQ9")]
    [InlineData("U7J")]
    [InlineData("Unranked")]
    [InlineData("Impossible")]
    [InlineData("Censored")]
    [InlineData("<b>U1</b>")]
    [InlineData("U1\n")]
    public void InvalidOrLegacyDifficultyDoesNotClaimOfficialStatus(string input)
    {
        Assert.Null(TufRating.Parse(345, input));
        Assert.Null(TufRating.Parse(0, "P1"));
    }

    [Fact]
    public async Task MatchesTheChartWithoutSendingItsMetadataAndPersistsOnlyTheRating()
    {
        var chart = TufChart.Read(Chart)!;
        Assert.Equal(20, chart.Tiles);
        Assert.Equal(1, chart.Midspins);
        var rating = await Client().ResolveAsync(chart, TestContext.Current.CancellationToken);
        Assert.Equal("G7", rating?.Code);
        Assert.Equal(71, rating?.LevelId);
        Assert.Equal("https://api.tuforums.com/v2/database/levels?limit=50&query=tilecount%3A20", _urls[0]);
        Assert.Equal("https://api.tuforums.com/v2/database/levels/71/level.adofai", _urls[1]);
        var text = File.ReadAllText(FileName);
        Assert.DoesNotContain("Private", text);
        Assert.DoesNotContain("Unpublished", text);
        Assert.DoesNotContain("adofai", text);
        Assert.DoesNotContain("angleData", text);
        Assert.Equal(rating, await Client().ResolveAsync(TufChart.Read(Chart)!, TestContext.Current.CancellationToken));
        Assert.Equal(2, _urls.Count);
    }

    [Theory]
    [InlineData(true, false, 71)]
    [InlineData(false, true, 73)]
    [InlineData(true, true, null)]
    public async Task AutomaticMidspinsCanBeIndexedEitherWayButMustHaveOneMatch(bool asAuto, bool asMid, int? expected)
    {
        // #15785、#11003 计为自动砖，#11753、#1388、#8974 计为中旋。动作结束后的中旋始终扣除。
        var text = Chart.Replace("999,0,0", "999,0,999").Replace("\"actions\":[", """
            "actions":[{"floor":3,"eventType":"AutoPlayTiles","enabled":true},
                       {"floor":6,"eventType":"AutoPlayTiles","enabled":false},
            """);
        var chart = TufChart.Read(text)!;
        Assert.Equal(20, chart.Tiles);
        Assert.Equal(1, chart.Midspins);
        var second = JObject.Parse(With("tilecount", 19));
        second["id"] = 73;
        second["midspinCount"] = 2;
        var client = new TufClient(FileName, (url, _, _) =>
        {
            _urls.Add(url);
            if (url.EndsWith("/level.adofai", StringComparison.Ordinal)) return Task.FromResult(text);
            if (url.EndsWith("%3A20", StringComparison.Ordinal)) return Task.FromResult(asAuto ? Search(Row) : Search());
            if (url.EndsWith("%3A19", StringComparison.Ordinal)) return Task.FromResult(asMid ? Search(second.ToString()) : Search());
            throw new InvalidDataException();
        }, () => _now);
        var result = await client.ResolveAsync(chart, TestContext.Current.CancellationToken);
        Assert.Equal(expected, result?.LevelId);
        Assert.Equal(expected == null ? 2 : 3, _urls.Count);
        Assert.Contains(_urls, url => url.EndsWith("%3A19", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LegacyCountsIncludeAllMidspinsOnlyWhenBothBreakdownsAreExplicitlyNull()
    {
        var chart = TufChart.Read(Chart)!;
        var legacy = JObject.Parse(With("tilecount", 21));
        legacy["midspinCount"] = legacy["autoTileCount"] = JValue.CreateNull();
        var client = new TufClient(FileName, (url, _, _) =>
        {
            _urls.Add(url);
            return Task.FromResult(url.EndsWith("/level.adofai", StringComparison.Ordinal) ? _verification :
                url.EndsWith("%3A21", StringComparison.Ordinal) ? Search(legacy.ToString()) : Search());
        }, () => _now);
        Assert.Equal("G7", (await client.ResolveAsync(chart, TestContext.Current.CancellationToken))?.Code);
        Assert.Equal(3, _urls.Count);
        _now = _now.AddDays(2);
        _verification = Chart.Replace("90,90", "45,45");
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        _now = _now.AddDays(2);
        _verification = Chart;
        legacy.Remove("midspinCount");
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(8, _urls.Count);
    }

    [Fact]
    public async Task StrippedPublicChartUsesTheSearchMetadataAndStillChecksEveryNote()
    {
        var row = JObject.Parse(With("song", "Unpublished 🌙"));
        row["artist"] = "Private Artist";
        _search = Search(row.ToString());
        _verification = Chart.Replace("Unpublished 🌙", "").Replace("Private Artist", "");
        var chart = TufChart.Read(Chart)!;
        Assert.NotNull(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        _now = _now.AddDays(2);
        var different = TufChart.Read(Chart.Replace("Private Artist", "Other").Replace("Unpublished", "Another"))!;
        Assert.Null(await Client().ResolveAsync(different, TestContext.Current.CancellationToken));
        _verification = _verification.Replace("90,90", "45,45");
        Assert.Null(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ShortAnonymousUniformPulseCannotIdentifyASong()
    {
        _verification = """
            {"settings":{"bpm":120},"angleData":[0,0,0,0,0],"actions":[]}
            """;
        var row = JObject.Parse(With("tilecount", 5));
        row["midspinCount"] = 0;
        _search = Search(row.ToString());
        Assert.Null(await Client().ResolveAsync(TufChart.Read(_verification)!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LateResponseAfterSwitchDoesNotWriteTheCacheOrBackOffOtherSongs()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var chart = TufChart.Read(Chart)!;
        var client = new TufClient(FileName, (url, _, _) =>
        {
            _urls.Add(url);
            if (_urls.Count == 2) stop.Cancel();
            return Task.FromResult(url.EndsWith("/level.adofai", StringComparison.Ordinal) ? Chart : Search(Row));
        }, () => _now);
        Assert.Null(await client.ResolveAsync(chart, stop.Token));
        Assert.False(client.TryCached(chart.Key, out _));
        Assert.False(File.Exists(FileName));
        _now = _now.AddSeconds(3);
        Assert.NotNull(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(4, _urls.Count);
    }

    [Fact]
    public async Task TimingEditsAreNotCoveredByOldCacheOrMatchingTitleAndTileCount()
    {
        var changed = Chart.Replace("90,90", "45,45");
        var original = TufChart.Read(Chart)!;
        var edit = TufChart.Read(changed)!;
        Assert.NotEqual(original.Key, edit.Key);
        var client = Client();
        Assert.NotNull(await client.ResolveAsync(original, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(edit, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(TufChart.Read(Chart.Replace("100}", "90}"))!, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(TufChart.Read(Chart.Replace("Hold", "Twirl"))!, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(TufChart.Read(Chart.Replace("\"duration\":1", "\"duration\":2"))!, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(TufChart.Read(Chart.Replace("Hold", "Multitap").Replace("\"duration\":1", "\"taps\":2"))!, TestContext.Current.CancellationToken));
        Assert.Null(await client.ResolveAsync(TufChart.Read(Chart.Replace("Private Artist", "Other").Replace("Unpublished", "Another"))!, TestContext.Current.CancellationToken));
        Assert.Equal("G7", (await client.ResolveAsync(original, TestContext.Current.CancellationToken))?.Name);
    }

    [Fact]
    public async Task OffsetCountdownAndRichTextDoNotChangeTheMusic()
    {
        var same = Chart.Replace("\"version\":15", "\"version\":15,\"countdownTicks\":8,\"offset\":234")
            .Replace("Unpublished", "<color=green>Unpublished</color>");
        Assert.Equal(TufChart.Read(Chart)!.Key, TufChart.Read(same)!.Key);
        Assert.NotNull(await Client().ResolveAsync(TufChart.Read(same)!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("isHidden", "true")]
    [InlineData("isAnnounced", "false")]
    [InlineData("isDeleted", "true")]
    [InlineData("toRate", "true")]
    [InlineData("diffId", "44")]
    [InlineData("bpm", "240")]
    [InlineData("id", "-1")]
    [InlineData("id", "\"../../another\"")]
    [InlineData("tilecount", "21")]
    [InlineData("midspinCount", "2")]
    [InlineData("difficulty", "null")]
    [InlineData("difficulty", "{\"type\":\"SPECIAL\",\"name\":\"G7\",\"id\":27}")]
    public async Task RejectsUnusableCandidatesWithoutProbingTheirFiles(string field, string raw)
    {
        _search = Search(With(field, JToken.Parse(raw)));
        Assert.Null(await Client().ResolveAsync(TufChart.Read(Chart)!, TestContext.Current.CancellationToken));
        Assert.Single(_urls);
    }

    [Fact]
    public async Task RequiredKeyLimitIsPartOfTheLocalIdentity()
    {
        var limited = Chart.Replace("\"version\":15", "\"version\":15,\"requiredMods\":[\"KeyLimiter\"]");
        _verification = limited;
        var original = TufChart.Read(limited)!;
        var withoutRule = TufChart.Read(Chart)!;
        Assert.NotEqual(original.Key, withoutRule.Key);
        var client = Client();
        Assert.NotNull(await client.ResolveAsync(original, TestContext.Current.CancellationToken));
        _now = _now.AddSeconds(2);
        Assert.Null(await client.ResolveAsync(withoutRule, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("distinct", 72)]
    [InlineData("both", null)]
    [InlineData("missing", null)]
    [InlineData("neither", null)]
    public async Task DistinctDurationsRequireBothPublicFilesAndExactlyOneMatch(string mode, int? id)
    {
        var first = JObject.Parse(With("levelLengthInMs", 11100));
        var second = JObject.Parse(With("levelLengthInMs", 11400));
        second["id"] = 72;
        _search = Search(first.ToString(), second.ToString());
        var chart = TufChart.Read(Chart)!;
        var client = new TufClient(FileName, (url, _, _) =>
        {
            _urls.Add(url);
            if (!url.EndsWith("/level.adofai", StringComparison.Ordinal)) return Task.FromResult(_search);
            var a = url.Contains("/71/");
            if (mode == "missing" && !a) throw new FileNotFoundException();
            var same = mode == "both" || mode == "missing" || (mode == "distinct" && !a);
            return Task.FromResult(same ? Chart : Chart.Replace("90,90", "45,45"));
        }, () => _now);
        var rating = await client.ResolveAsync(chart, TestContext.Current.CancellationToken);
        Assert.Equal(id, rating?.LevelId);
        Assert.Equal(3, _urls.Count);
    }

    [Fact]
    public async Task DifferentRulesSameChartOrTruncatedResultsNeverPickTheFirstMatch()
    {
        var chart = TufChart.Read(Chart)!;
        var second = JObject.Parse(With("id", 99));
        second["diffId"] = 34;
        second["difficulty"] = JObject.Parse("""{"id":34,"type":"PGU","name":"G14"}""");
        _search = Search(Row, second.ToString());
        Assert.Null(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        _now = _now.AddDays(1);
        var page = JObject.Parse(Search(Row));
        page["hasMore"] = true;
        _search = page.ToString();
        Assert.Null(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(2, _urls.Count);
    }

    [Fact]
    public async Task BuiltInLevelNeedsTheGameIdAndItsStoreLink()
    {
        var timing = LevelTiming.Read(Chart)!;
        var builtin = TufChart.Create(timing.Floors, 1, 120, 1, "", "", "1-X")!;
        var candidate = JObject.Parse(With("song", "Canonical (1-X)"));
        candidate["workshopLink"] = "https://store.steampowered.com/app/977950/A_Dance_of_Fire_and_Ice/";
        _search = Search(candidate.ToString());
        Assert.NotNull(await Client().ResolveAsync(builtin, TestContext.Current.CancellationToken));
        Assert.Equal(2, _urls.Count);
        Assert.Null(await Client().ResolveAsync(TufChart.Create(timing.Floors, 1, 120, 1, "", "", "11-X")!, TestContext.Current.CancellationToken));
        _now = _now.AddDays(2);
        candidate["workshopLink"] = "https://store.steampowered.com.invalid/app/977950/";
        _search = Search(candidate.ToString());
        Assert.Null(await Client().ResolveAsync(builtin, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BuiltInLevelRecognizesTheWorldAliasOnlyWithMatchingPublicTiming()
    {
        var timing = LevelTiming.Read(Chart)!;
        var builtin = TufChart.Create(timing.Floors, 1, 120, 1, "", "", "CETX-X")!;
        var candidate = JObject.Parse(With("song", "Title (CE-TX)"));
        candidate["workshopLink"] = "https://store.steampowered.com/app/977950/";
        _search = Search(candidate.ToString());
        Assert.Equal("G7", (await Client().ResolveAsync(builtin, TestContext.Current.CancellationToken))?.Code);
        _now = _now.AddDays(2);
        _verification = Chart.Replace("Hold", "Twirl");
        Assert.Null(await Client().ResolveAsync(builtin, TestContext.Current.CancellationToken));
        _verification = Chart;
        var other = TufChart.Create(timing.Floors, 1, 120, 1, "", "", "CET-X")!;
        Assert.Null(await Client().ResolveAsync(other, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BuiltInComparisonUsesActualIntervalsWhenSpeedAndAngleCompensate()
    {
        var floors = LevelTiming.Read(Chart)!.Floors.ToArray();
        floors[8] = floors[8] with { Speed = 2 };
        var builtin = TufChart.Create(floors, 1, 120, 1, "", "", "2-X")!;
        var candidate = JObject.Parse(With("song", "Title (2-X)"));
        candidate["workshopLink"] = "https://store.steampowered.com/app/977950/";
        _search = Search(candidate.ToString());
        var client = Client();
        Assert.Equal("G7", (await client.ResolveAsync(builtin, TestContext.Current.CancellationToken))?.Code);
        _now = _now.AddSeconds(2);
        var custom = TufChart.Create(floors, 1, 120, 1, "Unpublished 🌙", "Private Artist")!;
        Assert.Null(await client.ResolveAsync(custom, TestContext.Current.CancellationToken));
        _now = _now.AddSeconds(2);
        floors[8] = floors[8] with { Time = floors[8].Time + 0.002 };
        var shifted = TufChart.Create(floors, 1, 120, 1, "", "", "2-X")!;
        Assert.Null(await client.ResolveAsync(shifted, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BrokenResponsesAndMissingFilesDoNotOverrideLocalRating()
    {
        var chart = TufChart.Read(Chart)!;
        _search = "<!doctype html>";
        Assert.Null(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        _search = Search(Row);
        _verification = "{broken";
        Assert.Null(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        _verification = Chart;
        Assert.NotNull(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WarmLibraryReadsOnlyUnexpiredVerifiedResultsAndNeverSendsARequest()
    {
        var chart = TufChart.Read(Chart)!;
        Assert.NotNull(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
        _urls.Clear();
        File.AppendAllText(FileName, "\ninvalid line\n");
        var library = Client();
        await library.LoadCacheAsync();
        Assert.True(library.TryCached(chart.Key, out var cached));
        Assert.Equal("G7", cached?.Code);
        _now = _now.AddHours(24);
        Assert.False(library.TryCached(chart.Key, out _));
        Assert.Empty(_urls);
    }

    [Fact]
    public async Task MissingPublicChartDoesNotBlockLookupForTheNextLevel()
    {
        var first = TufChart.Read(Chart.Replace("Private Artist", "Different"))!;
        var next = TufChart.Read(Chart)!;
        var client = new TufClient(FileName, (url, _, _) =>
        {
            _urls.Add(url);
            if (_urls.Count == 2) throw new FileNotFoundException();
            return Task.FromResult(url.EndsWith("/level.adofai", StringComparison.Ordinal) ? Chart : Search(Row));
        }, () => _now);
        Assert.Null(await client.ResolveAsync(first, TestContext.Current.CancellationToken));
        Assert.True(client.TryCached(first.Key, out var none));
        Assert.Null(none);
        _now = _now.AddSeconds(3);
        Assert.NotNull(await client.ResolveAsync(next, TestContext.Current.CancellationToken));
        Assert.Equal(4, _urls.Count);
    }

    [Fact]
    public async Task UnreadablePublicFileDoesNotSuspendTheNextSongOrCacheTheFailure()
    {
        var first = TufChart.Read(Chart.Replace("Private Artist", "Different"))!;
        var second = TufChart.Read(Chart)!;
        var client = Client();
        _verification = "<html>temporarily unavailable</html>";
        Assert.Null(await client.ResolveAsync(first, TestContext.Current.CancellationToken));
        Assert.False(client.TryCached(first.Key, out _));
        _now = _now.AddSeconds(2);
        _verification = Chart;
        Assert.NotNull(await client.ResolveAsync(second, TestContext.Current.CancellationToken));
        Assert.Equal(4, _urls.Count);
    }

    [Fact]
    public async Task IncompleteRowsCannotHideAnAmbiguousMatch()
    {
        var chart = TufChart.Read(Chart)!;
        var response = JObject.Parse(Search(Row));
        ((JArray)response["results"]!).Add(JValue.CreateNull());
        response["total"] = 2;
        _search = response.ToString();
        var client = Client();
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Single(_urls);
        Assert.False(client.TryCached(chart.Key, out _));
    }

    [Fact]
    public async Task AChangedResponseShapeIsNotCachedAsAnUnlistedChart()
    {
        var chart = TufChart.Read(Chart)!;
        var client = Client();
        _search = """{"error":"temporarily unavailable"}""";
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.False(client.TryCached(chart.Key, out _));
        _now = _now.AddMinutes(2);
        _search = Search(Row);
        Assert.NotNull(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SimultaneousEntriesShareRequestsAndExpiredResultsAreRechecked()
    {
        var chart = TufChart.Read(Chart)!;
        var client = Client();
        var results = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => client.ResolveAsync(chart, TestContext.Current.CancellationToken)));
        Assert.All(results, r => Assert.Equal("G7", r?.Name));
        Assert.Equal(2, _urls.Count);
        _now = _now.AddHours(25);
        _search = Search();
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(4, _urls.Count);
        Assert.EndsWith("%3A20", _urls[2]);
        Assert.EndsWith("%3A21", _urls[3]);
        Assert.Null(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(4, _urls.Count);
        _now = _now.AddHours(7);
        _search = Search(Row);
        Assert.NotNull(await client.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(6, _urls.Count);
    }

    [Fact]
    public async Task OfflineBackoffAndCancellationDoNotPoisonPersistentCache()
    {
        var chart = TufChart.Read(Chart)!;
        var count = 0;
        var offline = new TufClient(FileName, (_, _, _) =>
        {
            count++;
            throw new HttpRequestException("offline");
        }, () => _now);
        Assert.Null(await offline.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Null(await offline.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
        _now = _now.AddMinutes(5);
        Assert.Null(await offline.ResolveAsync(chart, TestContext.Current.CancellationToken));
        Assert.Equal(2, count);
        Assert.False(File.Exists(FileName));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Null(await Client().ResolveAsync(chart, stop.Token));
        Assert.Empty(_urls);
        Assert.NotNull(await Client().ResolveAsync(chart, TestContext.Current.CancellationToken));
    }
}
