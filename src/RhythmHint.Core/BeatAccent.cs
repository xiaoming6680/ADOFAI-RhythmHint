using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 时间分组的 4K 强弱拍插件。所有判断使用原谱秒数和逻辑手区，按整个乐句决定是否采纳。
/// 保留落点、合并范围、长按时长和按键个数。实际键位及左撇子镜像统一留给 NotePlanner。
/// </summary>
internal sealed partial class BeatAccent
{
    // 用位集合比较按键，多押也能参与边界检查。此处 J/F 代表主手/副手的一号键。
    private const int D = 1, F = 2, J = 4, K = 8;
    private const double MaxStep = .200;
    private readonly int _count;
    private readonly int[] _base, _phase, _chosen;
    private readonly bool[] _free, _unheld;
    private readonly double[] _gap;
    private readonly Step[] _steps;
    private readonly double _reset, _jack;
    private readonly int _partner;

    private readonly record struct Step(double Time, double Angle, TrackAxis Axis, double Speed, bool Contiguous, bool Merged,
        double TerminalHold);
    private readonly record struct Span(int Start, int End);

    public static BeatAccent Apply(List<List<TileHit>> moments, List<PlannedNote> notes, FingeringOptions options, FingeringRhythm? rhythm)
    {
        var pass = new BeatAccent(moments, notes, options, rhythm);
        var high = options.Accent == AccentStrength.High;
        pass.ApplyPhrases(high);
        if (high) pass.ApplyTurns(options);
        pass.CheckPhase();
        pass.ApplyPulseLinks(options);
        pass.Commit(notes);
        return pass;
    }

    private BeatAccent(List<List<TileHit>> moments, List<PlannedNote> notes, FingeringOptions options, FingeringRhythm? rhythm)
    {
        _count = notes.Count;
        _reset = options.ResetWindow;
        _jack = options.JackWindow;
        _partner = options.OuterRoll ? -1 : 1;
        _steps = new Step[_count];
        _gap = new double[_count + 1];
        _gap[0] = _gap[_count] = double.PositiveInfinity;
        _base = new int[_count];
        _free = new bool[_count];
        _unheld = new bool[_count];
        var rest = Math.Max(_reset, _jack);
        var heldUntil = double.NegativeInfinity;
        for (var i = 0; i < _count; i++)
        {
            var note = notes[i];
            if (i > 0) _gap[i] = note.Time - notes[i - 1].Time;
            var axis = TrackAxis.None;
            var speed = 0.0;
            rhythm?.IncomingAxes.TryGetValue(note.TileIndex, out axis);
            rhythm?.IncomingSpeeds?.TryGetValue(note.TileIndex, out speed);
            var incomingHold = heldUntil;
            var hold = false;
            foreach (var lane in note.Lanes)
            {
                _base[i] |= 1 << lane.Key;
                if (lane.Value <= 0) continue;
                hold = true;
                heldUntil = Math.Max(heldUntil, note.Time + lane.Value);
            }
            if (hold && i > 0 && _gap[i] <= _reset) _free[i - 1] = false;
            _unheld[i] = _free[i] = note.Time > heldUntil + rest;
            // 只有独立的句尾长按可以随整串换手，保留原时长。重叠、占键和紧接松手的音一律锁住。
            var terminal = hold && note.Lanes.Count == 1 && note.Time > incomingHold + rest
                && (i + 1 == _count || notes[i + 1].Time >= heldUntil + rest);
            _steps[i] = new Step(note.Time, moments[i][0].Angle, axis, speed,
                i == 0 || note.TileIndex == notes[i - 1].LastTileIndex + 1, note.TileIndex != note.LastTileIndex,
                terminal ? moments[i][0].HoldSeconds : 0);
        }
        _chosen = (int[])_base.Clone();
        _phase = SuggestPhase(moments, notes, options, _base);
        for (var i = 0; i < _count; i++)
        {
            // 同时锁定二号键和它的搭档，兼容旧工具传入的一号键先按。
            var partner = i + _partner;
            _free[i] &= _base[i] is J or F && _phase[i] is J or F
                && (partner < 0 || partner >= _count || (_base[partner] is not (D or K) && _phase[partner] is not (D or K)));
        }
    }

    private IEnumerable<Span> Runs(Func<int, bool> match)
    {
        for (var i = 0; i < _count;)
        {
            if (!match(i)) { i++; continue; }
            var start = i++;
            while (i < _count && match(i)) i++;
            yield return new Span(start, i);
        }
    }

    private static bool Close(double a, double b) => Math.Abs(a - b) <= Math.Max(.001, .04 * b);
    private static bool Multiple(double dt, double unit, int first = 1)
    {
        for (var n = first; n <= 4; n++)
            if (Close(dt, n * unit)) return true;
        return false;
    }

    private bool NewRepeat(int i, int before, int after) => _gap[i] < _jack - Epsilon
        && (before & after & ~(_base[i - 1] & _base[i])) != 0;

    private void RejectShortReturns()
    {
        foreach (var (a, b) in Runs(i => _chosen[i] != _base[i]))
        {
            for (var i = Math.Max(a, 1); i <= b && i < _count; i++)
            {
                if (!NewRepeat(i, _chosen[i - 1], _chosen[i])) continue;
                Array.Copy(_base, a, _chosen, a, b - a);
                break;
            }
        }
    }

    private void CheckPhase()
    {
        // 也检查隔着别的音的同键回指。遇到冲突时整段回退，不拆开刚形成的轮指。
        RejectShortReturns();
        var last = new[] { -1, -1, -1, -1 };
        var lastBase = new[] { -1, -1, -1, -1 };
        var bad = new bool[_count];
        for (var i = 0; i < _count; i++)
        {
            for (var lane = 0; lane < Lanes.Count; lane++)
            {
                var bit = 1 << lane;
                if ((_chosen[i] & bit) != 0)
                {
                    var p = last[lane];
                    if (p >= 0 && _steps[i].Time - _steps[p].Time < _jack - Epsilon
                        && ((_base[i] & bit) == 0 || lastBase[lane] < 0 || _steps[i].Time - _steps[lastBase[lane]].Time >= _jack - Epsilon))
                    {
                        bad[i] = bad[p] = true;
                    }
                    last[lane] = i;
                }
                if ((_base[i] & bit) != 0) lastBase[lane] = i;
            }
        }

        foreach (var (a, b) in Runs(i => _chosen[i] != _base[i]))
        {
            if (Array.IndexOf(bad, true, a, b - a) >= 0)
                Array.Copy(_base, a, _chosen, a, b - a);
        }
    }

    private void Commit(List<PlannedNote> notes)
    {
        for (var i = 0; i < _count; i++)
        {
            if (_chosen[i] == _base[i]) continue;
            if (!_unheld[i] && _steps[i].TerminalHold <= 0) throw new InvalidOperationException("Accent changed a held action.");
            if (_chosen[i] == (D | F) && _base[i] == (J | K) && _steps[i].Merged)
            {
                notes[i].Lanes.Clear();
                notes[i].Lanes.Add(1, 0);
                notes[i].Lanes.Add(0, 0);
                continue;
            }
            var lane = _chosen[i] switch { J => 2, F => 1, K => 3, D => 0, _ => -1 };
            if (lane < 0 || notes[i].Lanes.Count != 1) throw new InvalidOperationException("Accent changed a protected action.");
            notes[i].Lanes.Clear();
            notes[i].Lanes.Add(lane, _steps[i].TerminalHold);
        }
    }
}
