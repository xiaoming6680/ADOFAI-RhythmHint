using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

public sealed partial class TufClient
{
    private const int BatchSize = 40; // TUF /levels/references 对 ids 的上限
    private readonly object _priority = new();
    private int _foreground;
    private CancellationTokenSource? _prefetch;
    private string? _prefetchKey;
    public string RefreshIssue { get; private set; } = "";

    /// <summary>启用时立即查档位表并核对旧评级。批量接口不会占住游玩、选曲的网络队列，也不延长逐砖核对的有效期。</summary>
    public Task<bool> RefreshAsync(CancellationToken stop) => Task.Run(async () =>
    {
        RefreshIssue = "cache";
        try
        {
            stop.ThrowIfCancellationRequested();
            await _gate.WaitAsync(stop).ConfigureAwait(false);
            DateTime started;
            IGrouping<int, string>[] ids;
            try
            {
                _cache.Load(_now());
                started = _now();
                ids = _cache.Verified(started);
            }
            finally { _gate.Release(); }
            stop.ThrowIfCancellationRequested();
            var grades = new Dictionary<int, string?>();
            RefreshIssue = "difficulties";
            var text = await GetMetadata("https://api.tuforums.com/v2/database/difficulties", stop).ConfigureAwait(false);
            foreach (var item in JArray.Parse(text))
            {
                if (item is not JObject row || Integer(row["id"]) < 0 || row["name"]?.Type != JTokenType.String)
                    return false;
                var grade = TufRating.Parse(1, (string?)row["name"]);
                if (grade != null && (string?)row["type"] != (grade.HasIcon ? "PGU" : "SPECIAL")) return false;
                grades.Add(Integer(row["id"]), grade?.Code);
            }
            if (!grades.Values.Any(value => value != null)) return false;
            for (var i = 0; i < ids.Length; i += BatchSize)
            {
                RefreshIssue = "references";
                if (i > 0) await Task.Delay(1000, stop).ConfigureAwait(false);
                var groups = new IGrouping<int, string>[Math.Min(BatchSize, ids.Length - i)];
                Array.Copy(ids, i, groups, 0, groups.Length);
                var batch = groups.Select(group => group.Key).ToArray();
                var url = Levels + "/references?ids=" + string.Join(",", batch.Select(id => id.ToString(CultureInfo.InvariantCulture)));
                var response = JObject.Parse(await GetMetadata(url, stop).ConfigureAwait(false));
                if (response["results"] is not JArray rows || rows.Count > batch.Length) return false;
                var current = new Dictionary<int, string?>();
                foreach (var row in rows)
                {
                    if (row is not JObject || row["toRate"]?.Type != JTokenType.Boolean) return false;
                    var id = Integer(row["id"]);
                    if (!batch.Contains(id) || current.ContainsKey(id)) return false;
                    // 待重评本身足以撤销旧档位，服务器可能已清空 diffId。
                    string? code = null;
                    if (!(bool)row["toRate"]! && !grades.TryGetValue(Integer(row["diffId"]), out code)) return false;
                    current.Add(id, code);
                }
                // 被撤下的关卡不再出现在批量接口中。无法解析的响应不走到这里。
                foreach (var id in batch) if (!current.ContainsKey(id)) current.Add(id, null);
                await _gate.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    stop.ThrowIfCancellationRequested();
                    _cache.RejectChanged(groups, current, started, _now());
                }
                finally { _gate.Release(); }
            }
            stop.ThrowIfCancellationRequested();
            RefreshIssue = "";
            return true;
        }
        catch (Exception ex)
        {
            // 仅记录阶段和错误类型。首次连接失败仍可用未过期的缓存，单关查询独立重试。
            if (ex is ServerBusyException busy) PauseSearches(busy.RetryAfter);
            RefreshIssue += " / " + ex.GetType().Name;
            return false;
        }
    });

    private async Task<string> GetMetadata(string url, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        timeout.Token.ThrowIfCancellationRequested();
        var result = await _get(url, 512 * 1024, timeout.Token).ConfigureAwait(false);
        timeout.Token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>游玩或选中一首时，复用同一首正在下载的文件。其他曲目的后台工作中断后会自动续查。</summary>
    public Task<TufRating?> ResolveAsync(TufChart chart, CancellationToken stop = default) => Task.Run(async () =>
    {
        if (stop.IsCancellationRequested) return null;
        string key;
        try { key = chart.Key; }
        catch (Exception) { return null; }
        if (TryCached(key, out var known)) return known;
        CancellationTokenSource? pause;
        lock (_priority)
        {
            _foreground++;
            pause = _prefetchKey == key ? null : _prefetch;
        }
        try
        {
            try { pause?.Cancel(); }
            catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { }
            return await Resolve(chart, stop).ConfigureAwait(false);
        }
        finally { lock (_priority) _foreground--; }
    });

    public Task<TufRating?> PrefetchAsync(TufChart chart, CancellationToken stop) => Task.Run(async () =>
    {
        try
        {
            if (stop.IsCancellationRequested) return null;
            var key = chart.Key;
            while (!stop.IsCancellationRequested)
            {
                if (TryCached(key, out var known)) return known;
                using var current = CancellationTokenSource.CreateLinkedTokenSource(stop);
                bool acquired;
                lock (_priority)
                {
                    acquired = _foreground == 0 && _prefetch == null;
                    if (acquired)
                    {
                        _prefetchKey = key;
                        _prefetch = current;
                    }
                }
                if (!acquired)
                {
                    await Task.Delay(50, stop).ConfigureAwait(false);
                    continue;
                }
                try
                {
                    var result = await Resolve(chart, current.Token).ConfigureAwait(false);
                    if (!current.IsCancellationRequested) return result;
                }
                finally
                {
                    lock (_priority)
                    {
                        _prefetch = null;
                        _prefetchKey = null;
                    }
                }
            }
        }
        catch (Exception) { } // 取消或损坏的单谱不影响下一首。
        return null;
    });
}
