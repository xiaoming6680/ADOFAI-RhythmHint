using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 曲库的「估算全部难度」（2026-12-14 用户：做一个一键估算所有曲子的按钮，但不强制抢占前台，要能看到进度条）：
/// 不开游戏、不载入关卡，在一条低优先级的后台线程上逐首读关卡文件、算出每块砖的时间（<see cref="LevelTiming"/>）、估算难度（<see cref="DifficultyEstimator"/>），
/// 一次只算一首；主线程每帧取结果写进曲库（<see cref="LevelLibrary.Remember"/>，存进 level-stats.tsv，下次打开不用重算）。
/// 读得出、但没有要按的砖的关卡（只有装饰、镜头事件）记为「无可按砖块」（<see cref="LevelStats.NoHits"/>），不算失败、下次不再重算；
/// 真正读不出来的关卡（文件坏、JSON 无法解析）记为失败、在日志里写明是哪一关，接着算下一首，不中断。
/// 可以取消；离开编辑器后照常在后台算完（低优先级，不抢打歌的 CPU）。
/// </summary>
internal sealed class LibraryEstimator
{
    private readonly ConcurrentQueue<(string Path, LevelStats? Stats, TufChart? Chart, string? Error)> _results = new();
    private Thread? _thread;
    private volatile bool _cancel;

    public int Total { get; private set; }

    public int Done { get; private set; }

    public int Failed { get; private set; }

    /// <summary>读得出、但没有要按的砖的关卡数（不算失败）。</summary>
    public int NoHits { get; private set; }

    /// <summary>正在算（还有没算完的）。</summary>
    public bool Running => _thread != null && Done < Total;

    /// <summary>算完或取消的时刻（进度条淡出用）；还在算时为负无穷。</summary>
    public float FinishedAt { get; private set; } = float.NegativeInfinity;

    /// <summary>开始估算这些关卡（已经在算时不重复开）。</summary>
    public void Start(IReadOnlyList<string> paths, bool selected = false)
    {
        if (Running || paths.Count == 0)
        {
            return;
        }

        _cancel = false;
        Total = paths.Count;
        Done = 0;
        Failed = 0;
        NoHits = 0;
        FinishedAt = float.NegativeInfinity;
        var list = new List<string>(paths);
        var online = Main.Settings.PreferTuf;
        _thread = new Thread(() => Work(list, selected, online)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "RhythmHint difficulty" };
        _thread.Start();
    }

    public void Cancel()
    {
        _cancel = true;
    }

    /// <summary>主线程每帧调用：取出算好的结果交给 <paramref name="store"/>（没有要按的砖的关卡也交，带 <see cref="LevelStats.NoHits"/>）；算完、取消后记下时刻。</summary>
    public void Poll(Action<string, LevelStats, TufChart?> store, float now)
    {
        while (_results.TryDequeue(out var r))
        {
            Done++;
            if (r.Stats is { } stats)
            {
                if (stats.NoHits != null)
                {
                    NoHits++;
                }

                store(r.Path, stats, r.Chart);
            }
            else
            {
                Failed++;
                Main.Mod.Logger.Warning($"曲库: 估算难度读不出这一关, 已跳过: {r.Path} ({r.Error})");
            }
        }

        if (_thread != null && (Done >= Total || (_cancel && !_thread.IsAlive)))
        {
            _thread = null;
            FinishedAt = now;
            Main.Mod.Logger.Log($"曲库: 估算难度完成 {Done - Failed - NoHits} 首, 无可按砖块 {NoHits} 首, 读不出 {Failed} 首 (各首的路径见上面的警告)" + (_cancel ? " (已取消)" : string.Empty));
        }
    }

    private void Work(List<string> paths, bool selected, bool online)
    {
        foreach (var path in paths)
        {
            if (_cancel)
            {
                return;
            }

            // 每一首都接住全部异常：一张怪谱出错只算这一首失败，接着算下一首（原来只接住读文件和解析的异常，
            // 别的异常会让线程直接结束、进度条一直卡着；2026-12-14 主会话审查）。日志交给主线程写。
            try
            {
                var (stats, error) = Estimate(path, online, out var chart);
                // 批量估算只传摘要以便复用已核验的缓存，不把整批谱留在内存或逐首联网。
                _results.Enqueue((path, stats, selected ? chart : null, error));
            }
            catch (Exception ex)
            {
                _results.Enqueue((path, null, null, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }
    }

    /// <summary>
    /// 估算一首。读得出、但没有要按的砖时返回带 <see cref="LevelStats.NoHits"/>（读之前的文件修改时间和大小）的空记录；
    /// 读不出来（文件坏、JSON 无法解析）时 Stats 为 null、Error 是原因（英文，主线程写进日志）。
    /// 读文件和解析以外的异常往外抛，由 <see cref="Work"/> 记成失败。
    /// </summary>
    private static (LevelStats? Stats, string? Error) Estimate(string path, bool online, out TufChart? chart)
    {
        chart = null;
        try
        {
            // 先记下文件的修改时间和大小再读：读的时候文件被改了，记下的和曲库扫到的对不上，下次会重新估算
            var stamp = LevelFileStamp.Of(new FileInfo(path));
            var text = File.ReadAllText(path);
            var times = LevelTiming.Read(text);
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

            var header = LevelHeader.Parse(text);
            var pitch = header?.Pitch ?? 100;
            var estimate = DifficultyEstimator.Estimate(hits, pitch > 0 ? pitch / 100 : 1);
            // 与 EditSession.End 同一坐标，保留首拍前的时间，音高只参与难度估算。
            var seconds = Math.Round(hits[hits.Count - 1].Time, 1);
            if (online && header != null)
            {
                try
                {
                    chart = TufChart.FromFile(times, header);
                    _ = chart?.Key;
                }
                catch (Exception) { chart = null; } // 评级核对失败不影响已有的估算。
            }
            return (new LevelStats(estimate.Tier, seconds, hits.Count) { Rated = stamp, TufKey = chart?.ReadyKey }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
        {
            // 读不出来的关卡记为失败，原因交给主线程写日志（后台线程不写日志）
            return (null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
