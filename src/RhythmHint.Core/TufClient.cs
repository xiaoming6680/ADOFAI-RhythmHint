using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>
/// TUF 只读接口。只查询公开档位表、砖数与已知的公开关卡编号。
/// 调用者不等待网络，关掉开关、切换目标或卸载时可取消。所有读取、比对、写盘都在工作线程上。
/// </summary>
public sealed partial class TufClient
{
    private const string Levels = "https://api.tuforums.com/v2/database/levels";
    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    }));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<string, int, CancellationToken, Task<string>> _get;
    private readonly Func<DateTime> _now;
    private readonly TufCache _cache;
    private long _retry;
    private int _failures;
    private sealed class ServerBusyException : HttpRequestException
    {
        internal ServerBusyException(double seconds) => RetryAfter = Math.Max(60, Math.Min(86400, seconds));
        internal double RetryAfter { get; }
    }
    private DateTime _nextSearch;

    public TufClient(string path, Func<string, int, CancellationToken, Task<string>>? get = null, Func<DateTime>? now = null)
    {
        _cache = new TufCache(path);
        _get = get ?? Download;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>供曲库即时读缓存，不触发 I/O。命中过未收录的谱时返回 true，rating 为空。</summary>
    public bool TryCached(string? key, out TufRating? rating) => _cache.TryGet(key, _now(), out rating);
    public int Revision => _cache.Revision;
    public bool BackingOff => _now().Ticks < Interlocked.Read(ref _retry);
    public double RetrySeconds => Math.Max(0, (Interlocked.Read(ref _retry) - _now().Ticks) / (double)TimeSpan.TicksPerSecond);

    private void PauseSearches(double seconds)
    {
        // 元数据和逐首查询可同时收到限流。保留服务端要求的较长等待时间。
        var until = _now().AddSeconds(seconds).Ticks;
        long previous;
        do
        {
            previous = Interlocked.Read(ref _retry);
            if (previous >= until) return;
        } while (Interlocked.CompareExchange(ref _retry, until, previous) != previous);
    }

    /// <summary>曲库行首次显示前在后台读取磁盘。此操作不访问网络，和后续查询共用同一把锁。</summary>
    public Task LoadCacheAsync() => Task.Run(async () =>
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _cache.Load(_now()); }
        finally { _gate.Release(); }
    });

    private async Task<TufRating?> Resolve(TufChart chart, CancellationToken stop)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            var key = chart.Key;
            await _gate.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                stop.ThrowIfCancellationRequested();
                var now = _now();
                _cache.Load(now);
                stop.ThrowIfCancellationRequested();
                if (_cache.TryGet(key, now, out var rating)) return rating;
                if (BackingOff) return null;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var token = timeout.Token;
                try
                {
                    IEnumerable<JToken>? rows = await Search(chart.Tiles, token).ConfigureAwait(false);
                    // 只有两种属性重叠时才查两种口径。合并后一起判重，不能挑对自己有利的一条。
                    if (rows != null && chart.AutomaticMidspins > 0)
                    {
                        var alternate = await Search(chart.Tiles - chart.AutomaticMidspins, token).ConfigureAwait(false);
                        rows = alternate == null ? null : rows.Concat(alternate);
                    }
                    // #10851 等未拆分中旋、自动砖的旧记录按总砖数索引。
                    // 只有正常搜索明确返回空集才补查一次。分页、歧义、未评级等均不绕过。
                    else if (rows is JArray { Count: 0 } && chart.Midspins > 0)
                    {
                        rows = await Search(chart.Tiles + chart.Midspins, token).ConfigureAwait(false);
                    }
                    if (rows != null && Candidates(chart, rows) is { Count: > 0 } candidates)
                    {
                        try
                        {
                            // 所有候选共用下载时限。任一文件无法核对，就不能认定另一条为唯一匹配。
                            timeout.CancelAfter(TimeSpan.FromSeconds(30));
                            foreach (var candidate in candidates)
                            {
                                var target = Levels + "/" + candidate.Rating.LevelId.ToString(CultureInfo.InvariantCulture) + "/level.adofai";
                                token.ThrowIfCancellationRequested();
                                var text = await _get(target, 12 * 1024 * 1024, token).ConfigureAwait(false);
                                token.ThrowIfCancellationRequested();
                                var source = TufChart.ReadCancellable(text, token);
                                if (source == null) return null;
                                if (!chart.Match(source, candidate.Song, candidate.Artist)) continue;
                                if (rating != null)
                                {
                                    rating = null;
                                    break;
                                }
                                rating = candidate.Rating;
                            }
                        }
                        catch (FileNotFoundException) { rating = null; } // 这首没有公开谱面，别让其他关卡也等一分钟。
                        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or OverflowException or Newtonsoft.Json.JsonException)
                        {
                            // 文件过大、编码或数据损坏只影响当前谱。既不缓存「未收录」，也不阻断下一首。
                            return null;
                        }
                    }

                    token.ThrowIfCancellationRequested();
                    _failures = 0;
                    _cache.Store(key, rating, _now());
                    return rating;
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    // 第一次连接失败尽快重试。限流、连续失败时避让，不把服务故障记成未收录。
                    _failures++;
                    PauseSearches(ex is ServerBusyException busy ? busy.RetryAfter : _failures == 1 ? 5 : 60);
                    return null;
                }
            }
            finally { _gate.Release(); }
        }
        catch (Exception) { return null; } // 取消、异常谱面或本机存储不可用都不影响游玩。
    }

    private async Task<JArray?> Search(int count, CancellationToken token)
    {
        var now = _now();
        if (_nextSearch > now) await Task.Delay((int)Math.Min(1000, Math.Ceiling((_nextSearch - now).TotalMilliseconds)), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        _nextSearch = _now().AddSeconds(1);
        var url = Levels + "?limit=50&query=tilecount%3A" + count.ToString(CultureInfo.InvariantCulture);
        var body = await _get(url, 2 * 1024 * 1024, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var response = JObject.Parse(body);
        if (response["results"] is not JArray rows || rows.Count > 50 ||
            rows.Any(row => row is not JObject || Integer(row["tilecount"]) != count) ||
            response["hasMore"]?.Type != JTokenType.Boolean || Integer(response["total"]) < 0)
            throw new InvalidDataException("Unexpected TUF response.");
        return (bool)response["hasMore"]! || Integer(response["total"]) != rows.Count ? null : rows;
    }

    private static bool SameCounts(TufChart chart, JObject row)
    {
        var count = Integer(row["tilecount"]);
        if (row["midspinCount"]?.Type == JTokenType.Null && row["autoTileCount"]?.Type == JTokenType.Null)
            return count == chart.Tiles + chart.Midspins;
        var midspins = Integer(row["midspinCount"]);
        return (count == chart.Tiles && midspins == chart.Midspins) ||
            (count == chart.Tiles - chart.AutomaticMidspins && midspins == chart.Midspins + chart.AutomaticMidspins);
    }

    private sealed record Listing(TufRating Rating, string Song, string Artist, double Duration);

    private static List<Listing>? Candidates(TufChart chart, IEnumerable<JToken> rows)
    {
        var matches = new List<Listing>(2);
        foreach (JObject row in rows)
        {
            if (!SameCounts(chart, row) ||
                row["bpm"]?.Type is not (JTokenType.Integer or JTokenType.Float) || !chart.SameBpm((double)row["bpm"]!) ||
                !Flag(row, "isAnnounced", true) || !Flag(row, "isDeleted", false) || !Flag(row, "isHidden", false)) continue;

            if (chart.BuiltIn.Length > 0 && !BuiltInCandidate(chart.BuiltIn, row)) continue;

            if (matches.Count >= 2 || !Flag(row, "toRate", false) || row["difficulty"] is not JObject difficulty ||
                Integer(difficulty["id"]) <= 0 || Integer(row["diffId"]) != Integer(difficulty["id"])) return null;
            var rating = TufRating.Parse(Integer(row["id"]), (string?)difficulty["name"]);
            if (rating == null || (string?)difficulty["type"] != (rating.HasIcon ? "PGU" : "SPECIAL")) return null;
            var duration = row["levelLengthInMs"]?.Type is JTokenType.Float or JTokenType.Integer
                ? (double)row["levelLengthInMs"]! : 0;
            // 同谱按判定等规则分列时不能任选其一。两条时长明显不同的记录可能是不同版本，
            // 允许下载两份核对。时长仅控制是否值得继续，不会直接决定评级。
            if (matches.Count == 1 && (matches[0].Rating.LevelId == rating.LevelId ||
                !(matches[0].Duration > 0 && duration > 0 && Math.Abs(matches[0].Duration - duration) >= 1))) return null;
            matches.Add(new Listing(rating, (string?)row["song"] ?? "", (string?)row["artist"] ?? "", duration));
        }
        return matches;
    }

    private static bool BuiltInCandidate(string id, JObject row)
    {
        if (!((string?)row["workshopLink"] ?? "").StartsWith("https://store.steampowered.com/app/977950/", StringComparison.OrdinalIgnoreCase))
            return false;
        var title = (string?)row["song"] ?? "";
        var start = title.LastIndexOf('(');
        if (start < 0 || !title.EndsWith(")", StringComparison.Ordinal)) return false;
        var code = title.Substring(start + 1, title.Length - start - 2);
        if (id.Equals(code, StringComparison.OrdinalIgnoreCase)) return true;
        // 特殊世界用完整世界名加 -X，网站有时把连接号放在世界名中（例如 CETX-X 对应 CE-TX）。
        // 仅用于挑选候选，仍须核对整张公开谱。
        return id.EndsWith("-X", StringComparison.OrdinalIgnoreCase) && code.IndexOf('-') > 0 &&
            code.Replace("-", "").Equals(id.Substring(0, id.Length - 2), StringComparison.OrdinalIgnoreCase);
    }

    private static int Integer(JToken? token) => token?.Type == JTokenType.Integer ? (int)token : -1;

    private static bool Flag(JObject row, string key, bool expected) =>
        row[key]?.Type == JTokenType.Boolean && (bool)row[key]! == expected;

    private static async Task<string> Download(string url, int limit, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("RhythmHint/2 (+https://github.com/xiaoming6680/ADOFAI-RhythmHint)");
        // Mono 可能在 Cancel 的调用线程上同步关闭网络流。切歌和关闭联网由 Unity 主线程发起，
        // 立即作废结果，实际中止连接交给线程池，避免在输入事件中等待网络清理。
        using var transport = new CancellationTokenSource();
        using var abort = stop.Register(() => ThreadPool.QueueUserWorkItem(_ =>
        {
            try { transport.Cancel(); }
            catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { }
        }));
        stop.ThrowIfCancellationRequested();
        using var response = await Http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, transport.Token).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            var retry = response.Headers.RetryAfter;
            throw new ServerBusyException((retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow))?.TotalSeconds ?? 60);
        }
        if (response.StatusCode == HttpStatusCode.NotFound) throw new FileNotFoundException();
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Could not read TUF response: " + (int)response.StatusCode);
        var length = response.Content.Headers.ContentLength;
        if (length > limit) throw new InvalidDataException("TUF response too large.");
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var cancel = transport.Token.Register(stream.Dispose);
        using var bytes = new MemoryStream((int)(length ?? 16384));
        var buffer = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, transport.Token).ConfigureAwait(false)) != 0)
        {
            stop.ThrowIfCancellationRequested();
            if (bytes.Length + count > limit) throw new InvalidDataException("TUF response too large.");
            bytes.Write(buffer, 0, count);
        }
        return new UTF8Encoding(false, true).GetString(bytes.GetBuffer(), 0, (int)bytes.Length).TrimStart('\uFEFF');
    }
}
