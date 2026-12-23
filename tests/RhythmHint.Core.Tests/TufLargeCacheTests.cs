using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class TufLargeCacheTests : IDisposable
{
    private const int Limit = 98304;
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private string FileName => Path.Combine(_folder, "tuf.tsv");
    private DateTime _now = new(2026, 12, 23, 1, 2, 3, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Key(int index)
    {
        var bytes = new byte[32];
        BitConverter.TryWriteBytes(bytes, index);
        return Convert.ToBase64String(bytes);
    }

    private static TufChart Chart(int bpm) => TufChart.Read($$"""
        {"settings":{"version":15,"artist":"Private","song":"Test","bpm":{{bpm}},"pitch":100},
         "angleData":[0,0,90,90,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0],"actions":[]}
        """)!;

    private TufClient Client() => new(FileName, (_, _, _) =>
        Task.FromResult("""{"results":[],"total":0,"hasMore":false}"""), () => _now);

    [Fact]
    public async Task FullLibraryRetainsVerifiedAndAllLiveMissesWhenOneMissExpires()
    {
        File.WriteAllLines(FileName, Enumerable.Range(0, Limit).Select(i => i switch
        {
            0 => $"{Key(i)}\t{_now.AddHours(-12).Ticks}\t71\tG4",
            1 => $"{Key(i)}\t{_now.AddHours(-5).Ticks}\t0\t-",
            _ => $"{Key(i)}\t{_now.Ticks}\t0\t-"
        }));
        var client = Client();
        await client.LoadCacheAsync();
        Assert.True(client.TryCached(Key(1), out _));
        _now = _now.AddHours(2);
        var chart = Chart(120);
        await client.ResolveAsync(chart, TestContext.Current.CancellationToken);
        var restart = Client();
        await restart.LoadCacheAsync();
        Assert.True(restart.TryCached(Key(0), out var verified));
        Assert.Equal("G4", verified?.Code);
        Assert.False(restart.TryCached(Key(1), out _));
        Assert.True(restart.TryCached(Key(2), out _));
        Assert.True(restart.TryCached(Key(Limit - 1), out _));
        Assert.True(restart.TryCached(chart.Key, out var missing));
        Assert.Null(missing);
        Assert.Equal(Limit, File.ReadLines(FileName).Count());
        _now = _now.AddHours(6);
        Assert.False(restart.TryCached(chart.Key, out _));
    }

    [Fact]
    public async Task SaturatedLibraryMakesRoomWithoutRewritingEverySubsequentResult()
    {
        File.WriteAllLines(FileName, Enumerable.Range(0, Limit)
            .Select(i => $"{Key(i)}\t{_now.AddSeconds((i - Limit) / 10).Ticks}\t0\t-"));
        var client = Client();
        var first = Chart(121);
        var second = Chart(122);
        await client.ResolveAsync(first, TestContext.Current.CancellationToken);
        var afterTrim = new FileInfo(FileName).Length;
        _now = _now.AddSeconds(2);
        await client.ResolveAsync(second, TestContext.Current.CancellationToken);
        Assert.InRange(new FileInfo(FileName).Length - afterTrim, 60, 100);
        var restart = Client();
        await restart.LoadCacheAsync();
        Assert.False(restart.TryCached(Key(0), out _));
        Assert.True(restart.TryCached(Key(Limit - 1), out _));
        Assert.True(restart.TryCached(first.Key, out _));
        Assert.True(restart.TryCached(second.Key, out _));
        Assert.InRange(File.ReadLines(FileName).Count(), Limit * 9 / 10, Limit);
    }

    [Fact]
    public async Task ConcurrentWritersPreserveOldTsvWithoutNewlineAndIndependentLookups()
    {
        File.WriteAllText(FileName, $"{Key(1)}\t{_now.Ticks}\t71\tG7");
        var charts = Enumerable.Range(121, 6).Select(Chart).ToArray();
        var clients = charts.Select(_ => Client()).ToArray();
        await Task.WhenAll(clients.Select(client => client.LoadCacheAsync()));
        await Task.WhenAll(clients.Select((client, i) => client.ResolveAsync(charts[i], TestContext.Current.CancellationToken)));
        var restart = Client();
        await restart.LoadCacheAsync();
        Assert.True(restart.TryCached(Key(1), out var verified));
        Assert.Equal("G7", verified?.Code);
        foreach (var chart in charts) Assert.True(restart.TryCached(chart.Key, out _));
        Assert.Equal(charts.Length + 1, File.ReadLines(FileName).Count());
    }

    [Fact]
    public async Task WaitingWriterDoesNotEraseAResultWrittenAfterItsClockSample()
    {
        var earlier = Client();
        await earlier.LoadCacheAsync();
        _now = _now.AddMilliseconds(20);
        var chart = Chart(120);
        await Client().ResolveAsync(chart, TestContext.Current.CancellationToken);
        _now = _now.AddMilliseconds(-20);
        await earlier.ResolveAsync(Chart(140), TestContext.Current.CancellationToken);
        Assert.False(earlier.TryCached(chart.Key, out _));
        _now = _now.AddMilliseconds(30);
        var restart = Client();
        await restart.LoadCacheAsync();
        Assert.True(restart.TryCached(chart.Key, out _));
        Assert.True(restart.TryCached(Chart(140).Key, out _));
    }

    [Fact]
    public async Task APartialWriteCannotTurnG12IntoG1AndRevocationSurvivesRestart()
    {
        File.WriteAllLines(FileName, new[]
        {
            $"{Key(1)}\t{_now.Ticks}\t71\tG7", $"{Key(1)}\t0\t0\t-",
            $"{Key(2)}\t{_now.Ticks}\t72\tG1\0"
        });
        var client = Client();
        await client.LoadCacheAsync();
        Assert.False(client.TryCached(Key(1), out _));
        Assert.False(client.TryCached(Key(2), out _));
        var chart = Chart(120);
        await client.PrefetchAsync(chart, new CancellationToken(true));
        Assert.Null(chart.ReadyKey);
    }
}
