using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>只留最近一张谱。主线程读 Unity 值，后台推拍线、转轨形、排键。首次显示前再核对全部输入。</summary>
internal sealed class KeyPlanCache
{
    private (int, int, int, double, bool)? _waiting;
    private double _changedAt;
    private bool _settling;
    private string _settings = "";
    private LevelAnalysis? _analysis;
    private Task<(LevelPlans? Plans, Exception? Error)>? _pending;
    private LevelPlans? _plans;
    private bool _warmFailed;
    private GameReader.HitReader? _reader;

    internal TufChart? Chart => _reader?.Chart;

    internal List<TileHit> ReadHits(LevelState level) => (_reader ??= new GameReader.HitReader()).Read(level, captureChart: true);

    internal void Leave()
    {
        _waiting = null;
        _reader = null;
        _warmFailed = false;
        _analysis = null;
        _pending = null;
        _plans = null;
    }

    internal void Prepare(LevelState level, Settings settings)
    {
        if (_warmFailed || _pending is { IsCompleted: false }) return;
        var fingerprint = GameReader.Fingerprint(level);
        if (_waiting != fingerprint)
        {
            _waiting = fingerprint;
            _changedAt = UnityEngine.Time.unscaledTimeAsDouble;
            _settling = true;
        }
        else if (!_settling && _analysis != null)
        {
            // 关窗松开滑条时，沿用刚才读过的砖和节拍在后台排键。真正显示前 Get 仍核对全部输入，
            // 包括编辑器只改了中间一块、首尾和总数都没变的情形。
            if (_settings != settings.FingeringKey)
            {
                ReadyForChange(settings);
                return;
            }
            if (_plans != null || _pending != null) return;
        }

        // 编谱时连续加砖、拖动、开文件都可能多次换列表。等输入稳定，F8/F9 先来则直接走 Get。
        if (_settling && level.Editing && UnityEngine.Time.unscaledTimeAsDouble - _changedAt < 0.45) return;
        _settling = false;
        try
        {
            var analysis = Select(level, ReadHits(level), settings);
            if (_plans != null || _pending != null) return;
            Queue(analysis, settings);
        }
        catch (Exception ex)
        {
            Failed(ex);
        }
    }

    /// <summary>已在显示这张谱时，旧排法照常跟着判定走。连续切换只排最新的设置，算好再一次换上。</summary>
    internal bool ReadyForChange(Settings settings)
    {
        if (_warmFailed || _analysis == null) return true;
        if (_pending is { IsCompleted: false }) return false;
        if (_settings == settings.FingeringKey) return true;
        try
        {
            _settings = settings.FingeringKey;
            _plans = null;
            Queue(_analysis, settings);
            return false;
        }
        catch (Exception ex)
        {
            Failed(ex);
            return true;
        }
    }

    private void Queue(LevelAnalysis analysis, Settings settings)
    {
        var data = GameReader.LevelData();
        var rate = data != null && data.pitch > 0 ? data.pitch / 100.0 : 1;
        var options = settings.ToFingering(levelBeat: analysis.Tempo.Crotchet);
        var auto = settings.AutoKeyCount;
        var manual = KeyCountChooser.Manual(settings.KeyCount).Keys;
        var custom = settings.UseCustomFingering;
        // 快速换关时允许丢弃旧任务。把异常随结果交给主线程，不让已丢弃的任务留下未观察异常。
        _pending = Task.Run<(LevelPlans?, Exception?)>(() =>
        {
            try
            {
                var plans = new LevelPlans(analysis.Hits, options, analysis.Path.Points, analysis.Tempo);
                if (!auto) plans.Automatic(manual);
                else if (plans.IsClassic) foreach (var keys in KeyLayout.Modes) plans.Automatic(keys);
                else KeyCountChooser.Choose(plans, rate, DifficultyTiers.Count);
                if (custom && analysis.Hits.Count > 0) _ = analysis.Chart;
                _ = analysis.Grid;
                _ = analysis.Estimate(rate);
                return (plans, null);
            }
            catch (Exception ex) { return (null, ex); }
        });
    }

    internal (LevelAnalysis Analysis, LevelPlans Plans) Get(LevelState level, List<TileHit> hits, Settings settings)
    {
        _waiting = GameReader.Fingerprint(level);
        _settling = false;
        var analysis = Select(level, hits, settings);
        if (_pending != null)
        {
            // 只等这张谱、这套设置的计算。首个音符就用最终排法。
            var (plans, error) = _pending.GetAwaiter().GetResult();
            _pending = null;
            if (error != null) Failed(error);
            _plans = plans;
        }

        _plans ??= new LevelPlans(hits, settings.ToFingering(levelBeat: analysis.Tempo.Crotchet), analysis.Path.Points, analysis.Tempo);
        return (analysis, _plans);
    }

    private LevelAnalysis Select(LevelState level, List<TileHit> hits, Settings settings)
    {
        var path = GameReader.ReadRawPath(level, hits);
        var tempo = GameReader.ReadTempo(level);
        var key = settings.FingeringKey;
        if (_analysis == null || !_analysis.Matches(hits, path, tempo))
            _analysis = new LevelAnalysis(hits, path, tempo);
        else if (_settings == key) return _analysis;

        _settings = key;
        _plans = null;
        _pending = null;
        return _analysis;
    }

    private void Failed(Exception ex)
    {
        _warmFailed = true;
        Main.Mod.Logger.Warning($"关卡预排失败，改在读谱时排键：{ex.Message}");
    }
}
