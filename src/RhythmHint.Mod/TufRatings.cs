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
                _ = _client.LoadCacheAsync();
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
    }

    internal bool Known(string? key) => Main.Settings.PreferTuf && key != null && _client?.TryCached(key, out _) == true;

    internal TufRating? Get(string? key) =>
        Main.Settings.PreferTuf && key != null && _client != null && _client.TryCached(key, out var rating) ? rating : null;

    private sealed class Slot
    {
        internal TufChart? Chart { get; private set; }
        private CancellationTokenSource? _stop;
        private Task<TufRating?>? _pending;
        private double _next;

        internal void Set(TufChart? chart)
        {
            if (ReferenceEquals(chart, Chart)) return;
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
                _next = now + 65;
                return;
            }
            if (now < _next) return;
            if (client.TryCached(Chart.ReadyKey, out _))
            {
                _next = now + 60;
                return;
            }
            _stop = new CancellationTokenSource();
            _pending = client.ResolveAsync(Chart, _stop.Token);
        }
    }
}
