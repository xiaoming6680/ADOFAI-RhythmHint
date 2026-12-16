using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>一次读谱共用同一份原谱数据。只有 4K 有强弱拍参考，文件参考保留各自的键数。</summary>
public sealed class LevelPlans
{
    private readonly IReadOnlyList<TileHit> _hits;
    private readonly FingeringOptions _options;
    private readonly FingeringRhythm _rhythm;
    private readonly Dictionary<(AccentStrength, int), List<PlannedNote>> _plans = new();

    public LevelPlans(IReadOnlyList<TileHit> hits, FingeringOptions options, IReadOnlyList<PathPoint> path)
    {
        _hits = hits;
        _options = options.Copy();
        _rhythm = FingeringRhythm.FromPath(path);
    }

    private readonly Dictionary<int, (double Rate, KeyPressure Pressure)> _pressure = new();

    internal KeyPressure Pressure(int keys, double rate)
    {
        if (_pressure.TryGetValue(keys, out var cached) && cached.Rate.Equals(rate)) return cached.Pressure;
        // 用同一方向估算键数，避免只切换轮指方向就让整首歌换成另一套键位。
        var notes = _options.OuterRoll ? Automatic(keys) : OuterRollPlan(keys);
        var value = KeyCountChooser.Measure(notes, rate, RepeatWindow);
        _pressure[keys] = (rate, value);
        return value;
    }

    private List<PlannedNote> OuterRollPlan(int keys)
    {
        var options = _options.Copy();
        options.Keys = keys;
        options.OuterRoll = true;
        return NotePlanner.Plan(_hits, options, _rhythm);
    }

    internal double RepeatWindow => Math.Min(_options.ResetWindow, _options.JackWindow);

    internal int MinimumKeys
    {
        get
        {
            var keys = 4;
            for (var i = 0; i < _hits.Count; i++)
            {
                if (_hits[i].Taps > 6) return 8;
                if (_hits[i].Taps > 4) keys = 6;
            }
            return keys;
        }
    }

    public List<PlannedNote> Automatic(int keys) => For(_options.Accent, keys);

    public List<PlannedNote> For(AccentStrength strength, int keys)
    {
        if (keys != Lanes.Count) strength = AccentStrength.Off;
        if (_plans.TryGetValue((strength, keys), out var found)) return found;
        var options = _options.Copy();
        options.Keys = keys;
        options.Accent = strength;
        var notes = NotePlanner.Plan(_hits, options, _rhythm);
        _plans.Add((strength, keys), notes);
        return notes;
    }

    public void AddReferences(SessionVariant variant, IEnumerable<FingeringCandidate> files)
    {
        // 2026-12-13 用户：没有标准排键了，编辑器不再对照不带强弱拍的那一份
        var keys = variant.Fingering.Keys;
        var refs = variant.AdditionalReferences;
        if (keys == Lanes.Count)
        {
            refs.Add("accentRegular", For(AccentStrength.Regular, keys));
            refs.Add("accentHigh", For(AccentStrength.High, keys));
        }

        foreach (var reference in FingeringMatcher.EditorReferences(files, _hits, Automatic(keys), _options.LeftHanded, keys))
            refs.Add("file:" + reference.Name, reference.Notes);
    }
}
