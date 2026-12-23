using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 曲库后台更新。低优先级线程独立计算本地档位，网络慢时仍可先看到估算。
/// 不开游戏、不载入关卡，在一条低优先级的后台线程上逐首读关卡文件、算出每块砖的时间（<see cref="LevelTiming"/>）、估算难度（<see cref="DifficultyEstimator"/>），
/// 一次只算一首；主线程每帧取结果写进曲库（<see cref="LevelLibrary.Remember"/>，存进 level-stats.tsv，下次打开不用重算）。
/// 读得出、但没有要按的砖的关卡（只有装饰、镜头事件）记为「无可按砖块」（<see cref="LevelStats.NoHits"/>），不算失败、下次不再重算；
/// 真正读不出来的关卡（文件坏、JSON 无法解析）记为失败、在日志里写明是哪一关，接着算下一首，不中断。
/// 可以取消；离开编辑器后照常在后台算完（低优先级，不抢打歌的 CPU）。
/// </summary>
internal sealed class LibraryEstimator
{
    internal sealed record Job(string Path, LevelStats Previous = default, long Priority = 0);
    private readonly BlockingCollection<(string Path, LevelStats? Stats, TufChart? Chart, string? Error)> _results = new(64);
    private Queue<string> _pending = new();
    private TufChart? _nextChart;
    private TufClient? _client;
    private CancellationTokenSource? _stop;
    private Task<(string Path, LevelStats Corrected)?>? _lookup;
    private volatile bool _needChart;
    private Task? _worker;
    private volatile bool _cancel;

    public int Total { get; private set; }

    public int Done { get; private set; }

    public int Failed { get; private set; }

    /// <summary>读得出、但没有要按的砖的关卡数（不算失败）。</summary>
    public int NoHits { get; private set; }

    /// <summary>正在算（还有没算完的）。</summary>
    public bool Running => _worker != null;
    public bool Online { get; private set; }

    /// <summary>算完或取消的时刻（进度条淡出用）；还在算时为负无穷。</summary>
    public float FinishedAt { get; private set; } = float.NegativeInfinity;

    /// <summary>开始估算这些关卡（已经在算时不重复开）。</summary>
    public void Start(List<Job> jobs, TufRatings? ratings = null, bool selected = false)
    {
        if (Running || jobs.Count == 0)
        {
            return;
        }

        _cancel = false;
        _client = !selected ? ratings?.Client : null;
        Online = _client != null;
        _needChart = Online;
        _stop = Online ? CancellationTokenSource.CreateLinkedTokenSource(ratings!.StopToken) : new CancellationTokenSource();
        var stop = _stop.Token;
        Total = jobs.Count;
        Done = 0;
        Failed = 0;
        NoHits = 0;
        FinishedAt = float.NegativeInfinity;
        var online = Online || (selected && Main.Settings.PreferTuf);
        // 快速切歌复用线程池。批量任务可能等待主线程消化结果，使用独立低优先级线程。
        _worker = selected ? Task.Run(() => Work(jobs, true, online, stop), stop) :
            Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                Work(jobs, false, online, stop);
            }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Cancel()
    {
        _cancel = true;
        _pending = new();
        _nextChart = null;
        try { _stop?.Cancel(); }
        catch (AggregateException) { }
    }

    /// <summary>主线程每帧调用：取出算好的结果交给 <paramref name="store"/>（没有要按的砖的关卡也交，带 <see cref="LevelStats.NoHits"/>）；算完、取消后记下时刻。</summary>
    public void Poll(LevelLibrary library, Action<string, LevelStats, TufChart?> store, float now)
    {
        if (_stop?.IsCancellationRequested == true && !_cancel) Cancel();
        if (_lookup is { IsCompleted: true })
        {
            if (!_cancel && _lookup.Status == TaskStatus.RanToCompletion && _lookup.Result is { } fix)
                store(fix.Path, fix.Corrected, null);
            _ = _lookup.Exception;
            _lookup = null;
            Done++;
        }
        // 缓存已齐的大曲库也分帧接收，不在一帧内更新上千个条目。
        for (var i = 0; i < (_cancel ? 64 : 16) && _results.TryTake(out var r); i++)
        {
            if (_cancel) continue;
            if (r.Stats is { } stats)
            {
                if (stats.NoHits != null)
                {
                    NoHits++;
                }

                store(r.Path, stats, _client == null ? r.Chart : null);
                if (_client != null && stats.TufKey != null && !_client.TryCached(stats.TufKey, out _) && !_client.BackingOff)
                {
                    if (_pending.Count == 0) _nextChart = r.Chart;
                    _pending.Enqueue(r.Path);
                    continue;
                }
            }
            else
            {
                Failed++;
                if (Failed <= 8) Main.Mod.Logger.Warning($"曲库: 估算难度读不出这一关, 已跳过: {r.Path} ({r.Error})");
            }
            Done++;
        }

        if (_client?.BackingOff == true && _pending.Count != 0)
        {
            // 网络异常时本地估算已经交付，恢复连接后重新检查，避免逐帧空转数万次。
            Done += _pending.Count;
            _pending = new();
            _nextChart = null;
        }
        for (var i = 0; i < 16 && _client != null && _lookup == null && _pending.Count != 0; i++)
        {
            // 等待网络时只排路径。重新取当前版本，避开已被移走的谱或过期的指纹。
            var path = _pending.Dequeue();
            var stats = library.StatsOf(path);
            var chart = _nextChart;
            _nextChart = null;
            if (stats.TufKey == null || !library.Current(path, stats) || _client.BackingOff ||
                _client.TryCached(stats.TufKey, out _)) Done++;
            else _lookup = CheckAsync(_client, path, stats, chart?.ReadyKey == stats.TufKey ? chart : null, _stop!.Token);
            _needChart = _pending.Count == 0;
        }

        if (_worker is { IsCompleted: true } && _results.Count == 0 && _lookup == null && _pending.Count == 0)
        {
            if (_worker.IsFaulted) Main.Mod.Logger.Warning($"曲库：难度检查中断：{_worker.Exception?.GetBaseException().Message}");
            _worker = null;
            _pending = new();
            _stop?.Dispose();
            _stop = null;
            _client = null;
            FinishedAt = now;
            Main.Mod.Logger.Log($"曲库：已处理难度 {Done}/{Total}，无可按砖块 {NoHits} 首，读不出 {Failed} 首" + (_cancel ? " (已取消)" : string.Empty));
        }
    }

    // 轮到这一首才取完整砖序列，期间改过的文件留给下次刷新。
    private static Task<(string Path, LevelStats Corrected)?> CheckAsync(TufClient client, string path, LevelStats stats,
        TufChart? chart, CancellationToken stop) =>
        Task.Run<(string, LevelStats)?>(async () =>
        {
            try
            {
                if (stop.IsCancellationRequested || client.TryCached(stats.TufKey, out _) ||
                    stats.Rated != LevelFileStamp.Of(new FileInfo(path))) return null;
                chart ??= TufChart.ReadCancellable(LevelFileReader.RatingText(path, stop), stop);
                if (chart == null || stop.IsCancellationRequested || stats.Rated != LevelFileStamp.Of(new FileInfo(path))) return null;
                // 老摘要无法命中时按实际文件重建。仍须核对公开谱，不能把旧摘要的评级移给新摘要。
                var key = chart.Key;
                await client.PrefetchAsync(chart, stop).ConfigureAwait(false);
                if (key != stats.TufKey && !stop.IsCancellationRequested && stats.Rated == LevelFileStamp.Of(new FileInfo(path)))
                    return (path, stats with { TufKey = key });
            }
            catch (Exception) { } // 文件正被保存或移走，继续下一首。
            return null;
        });

    private void Work(List<Job> jobs, bool selected, bool online, CancellationToken stop)
    {
        // 在工作线程排队，最近编辑、刚安装或修改的谱优先。
        jobs.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        foreach (var job in jobs)
        {
            var path = job.Path;
            if (stop.IsCancellationRequested)
            {
                return;
            }

            // 每一首都接住全部异常：一张怪谱出错只算这一首失败，接着算下一首（原来只接住读文件和解析的异常，
            // 别的异常会让线程直接结束、进度条一直卡着；2026-12-14 主会话审查）。日志交给主线程写。
            try
            {
                if (online && !selected && job.Previous.TufKey != null)
                {
                    // 上一版已有有效文件摘要，只需查评级，不再跑本地估算模型。
                    _results.Add((path, job.Previous, null, null), stop);
                    continue;
                }
                var (stats, error) = Estimate(job, online, stop, out var chart);
                // 只给即将开始核对的一首留完整序列，不能把整批长谱压在内存里。
                var send = selected || _needChart;
                if (send) _needChart = false;
                _results.Add((path, stats, send ? chart : null, error), stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _results.Add((path, null, null, $"{ex.GetType().Name}: {ex.Message}"), stop);
            }
        }
    }

    /// <summary>
    /// 估算一首。读得出、但没有要按的砖时返回带 <see cref="LevelStats.NoHits"/>（读之前的文件修改时间和大小）的空记录；
    /// 读不出来（文件坏、JSON 无法解析）时 Stats 为 null、Error 是原因（英文，主线程写进日志）。
    /// 读文件和解析以外的异常往外抛，由 <see cref="Work"/> 记成失败。
    /// </summary>
    private static (LevelStats? Stats, string? Error) Estimate(Job job, bool online, CancellationToken stop, out TufChart? chart)
    {
        chart = null;
        try
        {
            // 先记下文件的修改时间和大小再读：读的时候文件被改了，记下的和曲库扫到的对不上，下次会重新估算
            var stamp = LevelFileStamp.Of(new FileInfo(job.Path));
            var text = LevelFileReader.RatingText(job.Path, stop);
            stop.ThrowIfCancellationRequested();
            if (online && job.Previous.Rated == stamp && job.Previous.Tier > 0)
            {
                // 已用当前模型算过的旧版记录只缺谱面摘要，跳过整首难度模型。
                chart = TufChart.ReadCancellable(text, stop);
                return (job.Previous with
                {
                    TufKey = chart?.Key,
                    BeyondTufLimit = chart == null && LevelHeader.Parse(text, 0)?.Tiles > TufChart.MaxTiles,
                }, null);
            }
            var times = LevelTiming.ReadCancellable(text, stop);
            stop.ThrowIfCancellationRequested();
            if (times == null)
            {
                return (null, "level JSON or tile data could not be parsed");
            }

            var hits = FloorHits.From(times.Floors, times.Crotchet);
            if (hits.Count == 0)
            {
                return (new LevelStats(0, 0, 0) { NoHits = stamp }, null);
            }

            if (hits.Count < 2)
            {
                return (null, "only one tile to press, too few to estimate");
            }

            var header = LevelHeader.Parse(text, 0);
            stop.ThrowIfCancellationRequested();
            var pitch = header?.Pitch ?? 100;
            var estimate = DifficultyEstimator.Estimate(hits, pitch > 0 ? pitch / 100 : 1);
            // 与 EditSession.End 同一坐标，保留首拍前的时间，音高只参与难度估算。
            var seconds = Math.Round(hits[hits.Count - 1].Time, 1);
            var beyondLimit = times.Floors.Count > TufChart.MaxTiles + 1;
            if (online && !beyondLimit && header != null && !stop.IsCancellationRequested)
            {
                try
                {
                    chart = TufChart.FromFile(times, header);
                    _ = chart?.Key;
                }
                catch (Exception) { chart = null; } // 评级核对失败不影响已有的估算。
            }
            return (new LevelStats(estimate.Tier, seconds, hits.Count)
            {
                Rated = stamp,
                TufKey = chart?.ReadyKey,
                BeyondTufLimit = beyondLimit,
            }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
        {
            // 读不出来的关卡记为失败，原因交给主线程写日志（后台线程不写日志）
            return (null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
