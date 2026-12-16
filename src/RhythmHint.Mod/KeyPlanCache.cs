using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>只缓存最近一关。等玩家按键开始时先在后台试排，进入倒计时后复用，不在游玩中换键数。</summary>
internal sealed class KeyPlanCache
{
    private (int, int, int, double, bool)? _waiting;
    private string _settings = "";
    private double _beat;
    private List<TileHit>? _hits;
    private List<PathPoint>? _path;
    private Task<LevelPlans>? _pending;
    private LevelPlans? _plans;
    private bool _warmFailed;

    internal void Leave()
    {
        _waiting = null;
        _hits = null;
        _path = null;
        _pending = null;
        _plans = null;
    }

    internal void Prepare(LevelState level, Settings settings)
    {
        if (_warmFailed || _pending is { IsCompleted: false }) return;
        var fingerprint = GameReader.Fingerprint(level);
        if (_waiting == fingerprint && _settings == settings.FingeringKey) return;
        _waiting = fingerprint;
        try
        {
            // Unity 数据只在主线程读取。正式使用前比较完整输入，避免同砖数、同尾拍的不同谱串用。
            var hits = GameReader.ReadHits(level);
            var path = GameReader.ReadPath(level, hits);
            var beat = GameReader.Crotchet(level);
            if (Matches(hits, path, settings, beat)) return;
            var data = GameReader.LevelData();
            var rate = data != null && data.pitch > 0 ? data.pitch / 100.0 : 1;
            var options = settings.ToFingering(levelBeat: beat);
            var tempo = GameReader.ReadTempo(level);
            Remember(hits, path, settings, beat);
            _pending = Task.Run(() =>
            {
                var plans = new LevelPlans(hits, options, path, tempo);
                // 用最大收益权重决定哪些候选值得预排。实际选键仍用本关档位，倍率变化时重新计分。
                // 旧排法按难度选键数，不比较，三种键数各排一份备着。
                if (plans.IsClassic) foreach (var keys in KeyLayout.Modes) plans.Automatic(keys);
                else KeyCountChooser.Choose(plans, rate, DifficultyTiers.Count);
                return plans;
            });
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    internal LevelPlans Get(List<TileHit> hits, List<PathPoint> path, Settings settings, ChartTempo tempo)
    {
        var beat = tempo.Crotchet;
        if (Matches(hits, path, settings, beat))
        {
            if (_plans != null) return _plans;
            if (_pending != null)
            {
                try
                {
                    // 立即开始时只等本关尚未完成的计算，首个音符就使用最终选择。
                    return _plans = _pending.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Failed(ex);
                }
                finally { _pending = null; }
            }
        }

        Remember(hits, path, settings, beat);
        return _plans = new LevelPlans(hits, settings.ToFingering(levelBeat: beat), path, tempo);
    }

    private void Failed(Exception ex)
    {
        _warmFailed = true;
        Leave();
        Main.Mod.Logger.Warning($"自动键数预排失败，改在读谱时排键：{ex.Message}");
    }

    private void Remember(List<TileHit> hits, List<PathPoint> path, Settings settings, double beat)
    {
        _hits = hits;
        _path = path;
        _settings = settings.FingeringKey;
        _beat = beat;
        _plans = null;
        _pending = null;
    }

    private bool Matches(List<TileHit> hits, List<PathPoint> path, Settings settings, double beat)
    {
        if (_hits == null || _path == null || _hits.Count != hits.Count || _path.Count != path.Count ||
            _settings != settings.FingeringKey || !_beat.Equals(beat)) return false;
        for (var i = 0; i < hits.Count; i++)
            if (_hits[i] != hits[i]) return false;
        for (var i = 0; i < path.Count; i++)
            if (_path[i] != path[i]) return false;
        return true;
    }
}
