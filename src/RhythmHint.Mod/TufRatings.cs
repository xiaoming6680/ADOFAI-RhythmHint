using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>活跃关卡和曲库选中项各跟踪一份请求。只按本地指纹取结果，迟到的回包不能改写另一关。</summary>
internal sealed class TufRatings
{
    private readonly Slot _game = new();
    private readonly Slot _selection = new();
    private TufClient? _client;
    private bool _unavailable;
    private CancellationTokenSource? _lifetime;
    private Task<bool>? _refresh;
    private double _nextRefresh;
    private int _failedRefreshes;

    internal TufClient? Client => Main.Settings.PreferTuf && _lifetime != null ? _client : null;
    internal int Refreshed { get; private set; }
    internal bool LastRefreshSucceeded { get; private set; }
    internal int Revision => Client?.Revision ?? -1;
    internal CancellationToken StopToken => _lifetime?.Token ?? new CancellationToken(canceled: true);

    internal void Tick(TufChart? playing)
    {
        if (_unavailable) return;
        if (!Main.Settings.PreferTuf)
        {
            Stop();
            return;
        }
        try
        {
            if (_client == null)
            {
                _client = new TufClient(Path.Combine(EditSession.ProgressFolder, "tuf-ratings-v1.tsv"));
            }
            _lifetime ??= new CancellationTokenSource();
            var now = Time.unscaledTimeAsDouble;
            if (_refresh is { IsCompleted: true })
            {
                var success = _refresh.Status == TaskStatus.RanToCompletion && _refresh.Result;
                LastRefreshSucceeded = success;
                _failedRefreshes = success ? 0 : _failedRefreshes + 1;
                _nextRefresh = now + (_failedRefreshes switch { 0 => 6 * 3600, 1 => 5, 2 => 60, _ => 300 });
                _refresh = null;
                Refreshed++;
                if (success) Main.Mod.Logger.Log("TUF：已查询官方档位并检查缓存的评级");
                else if (_failedRefreshes == 1) Main.Mod.Logger.Warning($"TUF：评级更新稍后重试（{_client.RefreshIssue}）");
#if RHYTHMHINT_DEV
                if (AutoShot.Active) AutoShot.RatingRefresh(Refreshed, _client.RefreshIssue);
#endif
            }
            if (_refresh == null && now >= _nextRefresh && !_client.BackingOff)
            {
                var stop = _lifetime.Token;
#if RHYTHMHINT_DEV
                if (Refreshed == 0 && AutoShot.CancelFirstRatingCheck) stop = new CancellationToken(canceled: true);
#endif
                _refresh = _client.RefreshAsync(stop);
            }
            _game.Set(playing);
            _game.Poll(_client);
            _selection.Poll(_client);
        }
        catch (Exception ex)
        {
            // 旧版运行环境缺少依赖、取不到缓存目录等，不应触发 Overlay 的全局停用。
            _unavailable = true;
            Stop();
            Main.Mod.Logger.Warning($"TUF 评级暂不可用，继续使用本地估算（{ex.GetType().Name}）");
        }
    }

    internal void Select(TufChart? selected) => _selection.Set(!_unavailable && Main.Settings.PreferTuf ? selected : null);

    internal void Stop()
    {
        _game.Set(null);
        _selection.Set(null);
        try { _lifetime?.Cancel(); }
        catch (AggregateException) { }
        _lifetime?.Dispose();
        _lifetime = null;
        _refresh = null;
        _nextRefresh = 0;
        LastRefreshSucceeded = false;
        _failedRefreshes = 0;
    }

    internal bool Known(string? key) => key != null && Client?.TryCached(key, out _) == true;

    internal TufRating? Get(string? key) =>
        key != null && Client is { } client && client.TryCached(key, out var rating) ? rating : null;

    // 首音前只查内存。若跳过准备画面直接开局，补齐本地摘要，不等联网任务。
    internal TufRating? ForStart(TufChart? chart)
    {
        if (chart == null || Client == null) return null;
        try { return Get(chart.Key); }
        catch (Exception) { return null; }
    }

    private sealed class Slot
    {
        internal TufChart? Chart { get; private set; }
        private CancellationTokenSource? _stop;
        private Task<TufRating?>? _pending;
        private double _next;

        internal void Set(TufChart? chart)
        {
            if (ReferenceEquals(chart, Chart)) return;
            if (chart?.ReadyKey is { } key && Chart?.ReadyKey == key)
            {
                // 刷新目录时可能重建同一张谱的对象。不要取消仍然有效的请求再重新下载。
                Chart = chart;
                return;
            }
            try { _stop?.Cancel(); }
            catch (AggregateException) { } // 中止请求时，网络层关闭连接也可能抛错。
            _stop?.Dispose();
            _stop = null;
            _pending = null;
            Chart = chart;
            _next = 0;
        }

        internal void Poll(TufClient client)
        {
            if (Chart == null) return;
            var now = Time.unscaledTimeAsDouble;
            if (_pending != null)
            {
                if (!_pending.IsCompleted) return;
                if (_pending.Status == TaskStatus.RanToCompletion && _pending.Result is { } found)
                    Main.Mod.Logger.Log($"TUF：已核对 #{found.LevelId}，{found.Name}");
                _pending = null;
                _stop?.Dispose();
                _stop = null;
                _next = now + (client.TryCached(Chart.ReadyKey, out _) ? 1 :
                    client.BackingOff ? Math.Max(1, client.RetrySeconds) : 65);
                return;
            }
            if (now < _next || client.BackingOff) return;
            if (client.TryCached(Chart.ReadyKey, out _))
            {
                _next = now + 1;
                return;
            }
            _stop = new CancellationTokenSource();
            _pending = client.ResolveAsync(Chart, _stop.Token);
        }
    }
}
