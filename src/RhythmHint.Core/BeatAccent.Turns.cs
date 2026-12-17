using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

internal sealed partial class BeatAccent
{
    // 强弱拍把慢速同手段改成连续交替时，直角之间接上的直线也属于同一串。
    // 真正是否换手由用指阶段读取最终落点判定，原本断开的两串不能仅因首尾异手而相连。
    internal bool ExtendsAlternation(int i)
    {
        if (i == 0 || !_steps[i].Contiguous || _base[i] != _base[i - 1] || _chosen[i] == _chosen[i - 1]) return false;
        if (_gap[i] <= MaxStep + Epsilon) return true;
        // 高力度识别的慢折返也是连续交替。至少两个等时转向才能连起来，避免跨休止换指。
        bool Turn(int k) => k > 0 && k < _count && _steps[k].Contiguous && _chosen[k] != _chosen[k - 1]
            && _steps[k].Axis != TrackAxis.None && _steps[k - 1].Axis != TrackAxis.None
            && _steps[k].Axis != _steps[k - 1].Axis && (AtAngle(k, 90) || AtAngle(k, 270))
            && Close(_gap[k], _gap[i]) && SameSpeed(k, i);
        return Turn(i) && (Turn(i - 1) || Turn(i + 1));
    }

    // 强弱拍只看原始轨形。对等距、同速、连续的直角段，允许高力度重新选择起手。
    private bool Square(int i) => _free[i - 1] && _free[i] && _steps[i].Contiguous && _steps[i].Speed > 0
        && _gap[i] > _reset && _gap[i] <= MaxStep + Epsilon && Math.Abs(_steps[i].Angle - 90) < .5
        && _steps[i].Axis != TrackAxis.None && _steps[i - 1].Axis != TrackAxis.None
        && _steps[i].Axis != _steps[i - 1].Axis;

    private bool SameClock(int i, int reference) =>
        Square(i) && Math.Abs(_gap[i] - _gap[reference]) < Math.Max(.0003, .005 * _gap[reference])
        && SameSpeed(i, reference);

    private bool SameSpeed(int i, int reference) =>
        Math.Abs(_steps[i].Speed - _steps[reference].Speed) < _steps[reference].Speed * .0005;

    private int OnAxis(int i) => _steps[i].Axis == TrackAxis.Horizontal ? J : F;

    private void ApplyTurns(FingeringOptions options)
    {
        RepeatShortTurns();
        var chains = new List<Span>();
        for (var i = 1; i < _count;)
        {
            if (!Square(i)) { i++; continue; }
            var first = i++;
            while (i < _count && SameClock(i, first)) i++;
            if (i - first < 4) continue;
            var start = first - 1;
            chains.Add(new Span(start, i));
            var a = _gap[start] <= _reset ? start + 1 : start;
            var b = _gap[i] <= _reset ? i - 1 : i;
            if (b - a < 4) continue;
            if (a > 0 && NewRepeat(a, _chosen[a - 1], OnAxis(a))) continue;
            if (b < _count && NewRepeat(b, OnAxis(b - 1), _chosen[b])) continue;
            for (var j = a; j < b; j++) _chosen[j] = OnAxis(j);
        }

        RejectShortReturns();
        for (var i = 1; options.UseRoll && i < chains.Count; i++)
            JoinSplitStep(chains[i - 1], chains[i], options.OuterRoll);
        for (var i = 0; i < chains.Count; i++)
            CarryPulse(chains[i], i + 1 < chains.Count ? chains[i + 1] : new Span(_count, _count));
    }

    // 只有四下时，要求相邻的另一个小段也给出相同的拍型。
    private void RepeatShortTurns()
    {
        bool Eligible(int i) => _free[i] && _base[i] == J && _phase[i] == J
            && _steps[i].Axis != TrackAxis.None && Math.Min(_gap[i], _gap[i + 1]) > _reset;

        bool Repeats(int a, int b, int offset, double unit)
        {
            if (a + offset < 0 || b + offset > _count) return false;
            var separation = _gap[Math.Max(a, a + offset)];
            if (separation < 2.5 * unit || !Close(separation, Math.Round(separation / unit) * unit)) return false;
            for (var i = a; i < b; i++)
            {
                if (!Eligible(i + offset) || _steps[i + offset].Axis != _steps[i].Axis) return false;
                if (i > a && !Close(_gap[i + offset], unit)) return false;
            }
            return true;
        }

        foreach (var (lo, hi) in Runs(Eligible))
        {
            for (var a = lo; a + 1 < hi;)
            {
                var b = a + 1;
                var gap = _gap[b];
                if (gap > MaxStep + Epsilon || _steps[a].Axis == _steps[b].Axis) { a++; continue; }
                while (b < hi && _steps[b - 1].Axis != _steps[b].Axis && Close(_gap[b], gap)) b++;
                if (b - a >= 4 && (Repeats(a, b, b - a, gap) || Repeats(a, b, a - b, gap)))
                {
                    var valid = true;
                    for (var i = a + 1; i < b; i++) valid &= SameClock(i, a + 1);
                    if (valid)
                        for (var i = a; i < b; i++) _chosen[i] = OnAxis(i);
                }
                a = Math.Max(a + 1, b - 1);
            }
        }
    }

    // 两串直角之间把一步拆成两个半步时，前一手滚过去，下一手仍落在原拍点。
    // 水平双押后的两个短间隔没有这样的两端证据，不能凭速度触发轮指。
    private void JoinSplitStep(Span before, Span after, bool outerFirst)
    {
        var q = before.End;
        var p = after.Start;
        if (p != q + 1 || _gap[q] <= 0 || _gap[q] > _reset) return;
        var first = q - 1;
        var step = _gap[first];
        if (Math.Abs(_gap[p + 1] - step) >= .005 * step) return;
        for (var i = first; i <= p + 1; i++)
        {
            if (!_free[i] || !_steps[i].Contiguous || !SameSpeed(i, first)) return;
            if (i == q || i == p)
            {
                if (Math.Abs(2 * _gap[i] - step) >= .005 * step || !(_steps[i].Angle is > 0 and < 90)) return;
            }
        }
        if (_steps[p].Axis != _steps[first - 1].Axis || _steps[p + 1].Axis != _steps[first].Axis
            || Math.Abs(_steps[p].Angle + _steps[q].Angle - 90) > .5) return;
        var primary = OnAxis(first);
        var secondary = primary == J ? K : D;
        var other = primary == J ? F : J;
        if (_chosen[first - 2] != primary || _chosen[first - 1] != other
            || _chosen[p + 1] != primary || _chosen[p + 2] != other) return;

        int Proposed(int i) => i == first ? (outerFirst ? secondary : primary) : i == q ? (outerFirst ? primary : secondary) : other;
        for (var i = first; i <= p; i++)
        {
            var lane = Proposed(i);
            for (var k = i - 1; k >= 0 && _steps[i].Time - _steps[k].Time < _jack - Epsilon; k--)
                if (((k < first ? _chosen[k] : Proposed(k)) & lane) != 0) return;
            for (var k = p + 1; k < _count && _steps[k].Time - _steps[i].Time < _jack - Epsilon; k++)
                if ((_chosen[k] & lane) != 0) return;
        }
        for (var i = first; i <= p; i++) _chosen[i] = Proposed(i);
    }

    private bool Anchored(int start)
    {
        for (var i = start; i < start + 5; i++)
        {
            var main = (i - start) % 2 == 0;
            if (!_free[i] || _chosen[i] != (main ? J : F)
                || _steps[i].Axis != (main ? TrackAxis.Horizontal : TrackAxis.Vertical)) return false;
        }
        return true;
    }

    // 用实际时差累积拍位，允许少一个副手分拍，不能少主手拍点。只在末端能接回时整段生效。
    private void CarryPulse(Span before, Span after)
    {
        var end = before.End;
        if (after.Start <= end || !Anchored(end - 5)) return;
        var t0 = _steps[end - 1].Time;
        var step = (t0 - _steps[end - 5].Time) / 4;
        var tolerance = Math.Max(.00035, .005 * step);
        bool Fits(double actual, int n) => Math.Abs(actual - n * step) <= tolerance;
        bool Simple(int i) => _free[i] && _steps[i].Contiguous && _base[i] == J && _chosen[i] == J
            && _steps[i].Axis == TrackAxis.Horizontal
            && (Math.Abs(_steps[i].Angle - 180) < .5 || Math.Abs(_steps[i].Angle - 360) < .5);

        // 一次分拍之后连续接回两个完整的主手周期，也能独立证明前一段延续到这里。
        var tail = end + 3 < _count && end + 3 <= after.Start;
        for (var i = end; tail && i < end + 4; i++)
            tail = Simple(i) && Fits(_gap[i], i < end + 2 ? 1 : 2);

        bool Aligned()
        {
            if (after.End - after.Start < 5 || !Anchored(after.Start)
                || !Fits((_steps[after.Start + 4].Time - _steps[after.Start].Time) / 4, 1)) return false;
            var tick = 0;
            for (var i = end; i <= after.Start; i++)
            {
                if (!Simple(i)) return false;
                if (Fits(_gap[i], 1)) tick++;
                else if (tick % 2 == 0 && Fits(_gap[i], 2)) tick += 2;
                else return false;
                if (!Fits(_steps[i].Time - t0, tick)) return false;
            }
            return tick % 2 == 0;
        }
        if (Aligned())
        {
            for (var i = end; i < after.Start; i++)
                if (Math.Round((_steps[i].Time - t0) / step) % 2 == 1) _chosen[i] = F;
        }
        else if (tail) _chosen[end] = F;
    }
}
