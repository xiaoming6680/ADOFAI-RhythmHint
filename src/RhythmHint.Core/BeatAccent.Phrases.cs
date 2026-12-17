using System;

namespace RhythmHint.Core;

internal sealed partial class BeatAccent
{
    [Flags]
    private enum Evidence { None = 0, Slowing = 1, Subdivision = 2, Repeated = 4, SlowDotted = 8, Axis = 16, Pickup = 32 }

    private void ApplyPhrases(bool high)
    {
        var flags = new Evidence[_count];
        foreach (var (lo, hi) in Runs(i => _free[i]))
        {
            MarkRhythm(lo, hi, flags);
            MarkAxis(lo, hi, flags);
            if (!high) MarkPickups(lo, hi, flags);
        }
        foreach (var (a, b) in Runs(i => _base[i] != _phase[i]))
        {
            var all = ~Evidence.None;
            var any = Evidence.None;
            for (var i = a; i < b; i++)
            {
                if (!_free[i]) { all = Evidence.None; any |= Evidence.Slowing; break; }
                all &= flags[i];
                any |= flags[i];
            }
            if ((any & Evidence.Slowing) != 0) continue;
            if (!FitsEdges(a, b) || !FastEnough(a, b, high || (all & Evidence.Pickup) != 0)) continue;

            // 先比较两端主手的周期。证据相等时保留原有插音，或采纳反复出现的长短拍。
            var anchored = CompareAnchors(a, b);
            if (anchored == false) continue;
            if (anchored == null)
            {
                if ((any & Evidence.Subdivision) != 0) continue;
                if ((all & Evidence.Repeated) == 0 && ((all & Evidence.SlowDotted) != 0 || (all & Evidence.Axis) == 0))
                    continue;
            }
            Array.Copy(_phase, a, _chosen, a, b - a);
        }
    }

    private void MarkRhythm(int lo, int hi, Evidence[] flags)
    {
        void Mark(int a, int b, Evidence value)
        {
            for (var k = a; k < b; k++) flags[k] |= value;
        }

        // 渐慢穿过换手分界时，沿用标准排法的减速过渡。
        var start = lo;
        for (var i = lo + 2; i <= hi; i++)
        {
            if (i < hi && _gap[i] > _gap[i - 1] + .0001 && _gap[i] <= 1.15 * _gap[i - 1]) continue;
            if (i - start >= 5 && _gap[start + 1] <= _reset && _gap[i - 1] > _reset)
                Mark(start, i, Evidence.Slowing);
            start = i - 1;
        }
        for (var i = lo + 2; i + 2 < hi; i++)
        {
            var pulse = _gap[i] + _gap[i + 1];
            if (_base[i - 2] == J && _base[i - 1] == J && _base[i] == F && _base[i + 1] == J && _base[i + 2] == J
                && Close(_gap[i - 1], pulse) && Close(_gap[i + 2], pulse) && Close(_gap[i], _gap[i + 1]))
                Mark(i - 2, i + 3, Evidence.Subdivision);
        }

        for (var i = lo + 1; i + 3 < hi; i++)
        {
            var tick = Math.Min(_gap[i], _gap[i + 1]);
            var longer = Math.Max(_gap[i], _gap[i + 1]);
            if (tick <= 0 || tick > _reset || !Close(_gap[i], _gap[i + 2]) || !Close(_gap[i + 1], _gap[i + 3])
                || !Multiple(longer, tick, 2)) continue;
            var k = i;
            while (k < i + 4 && Advances(k, tick)) k++;
            if (k == i + 4) Mark(i - 1, k, Evidence.Repeated);
        }

        // 慢速的 3:4 重复不强制分手。
        for (var i = lo + 1; i + 1 < hi; i++)
        {
            var tick = Math.Min(_gap[i], _gap[i + 1]) / 3;
            if (tick < .1 || tick > .2 || !Close(Math.Max(_gap[i], _gap[i + 1]), 4 * tick)) continue;
            bool Dotted(int k) => Close(_gap[k], 3 * tick) || Close(_gap[k], 4 * tick);
            var first = i;
            var end = i + 2;
            while (first > lo + 1 && Dotted(first - 1)) first--;
            while (end < hi && Dotted(end)) end++;
            var threes = 0;
            var fours = 0;
            for (var k = first; k < end; k++)
            {
                if (Close(_gap[k], 3 * tick)) threes++;
                if (Close(_gap[k], 4 * tick)) fours++;
            }
            if (threes >= 2 && fours >= 2) Mark(first - 1, end, Evidence.SlowDotted);
            i = end - 2;
        }
    }

    // 轨形只佐证候选分拍，不能凭一个折角把整段直线改成交替。
    private void MarkAxis(int lo, int hi, Evidence[] flags)
    {
        bool Fits(int i) => _steps[i].Axis == (_phase[i] == J ? TrackAxis.Horizontal : TrackAxis.Vertical);
        for (var i = lo; i < hi;)
        {
            if (!Fits(i)) { i++; continue; }
            var a = i;
            var right = 0;
            do
            {
                if (_phase[i] == J) right++;
                i++;
            } while (i < hi && _gap[i] <= .6 && Fits(i));
            if (right >= 2 && i - a - right >= 2)
                for (var k = a; k < i; k++) flags[k] |= Evidence.Axis;
        }
    }

    // 同一串折返中，副手有时晚一拍进入，回主手却始终只隔一个分拍。
    // 至少三次完整往返，且同时出现普通和延迟的起手，中档才保留这种慢段分拍。
    private void MarkPickups(int lo, int hi, Evidence[] flags)
    {
        for (var i = lo + 1; i + 1 < hi; i++)
        {
            var unit = _gap[i + 1];
            if (unit <= _reset || unit > MaxStep + Epsilon) continue;
            var ordinary = false;
            var delayed = false;
            var end = i;
            while (end + 1 < hi && _phase[end - 1] == J && _phase[end] == F && _phase[end + 1] == J
                && (flags[end] & Evidence.Axis) != 0 && Close(_gap[end + 1], unit))
            {
                if (Close(_gap[end], unit)) ordinary = true;
                else if (Close(_gap[end], 3 * unit)) delayed = true;
                else break;
                end += 2;
            }
            if (ordinary && delayed && end - i >= 6)
                for (var j = i; j < end; j += 2) flags[j] |= Evidence.Pickup;
            if (end > i) i = end - 1;
        }
    }

    private bool Advances(int i, double unit) =>
        (_phase[i - 1] != _phase[i]) == (Math.Round(_gap[i] / unit) % 2 == 1);

    private bool FitsEdges(int a, int b)
    {
        for (var i = Math.Max(a, 1); i <= b && i < _count; i++)
        {
            if (_gap[i] > _reset) continue;
            var prior = i == a ? _base[i - 1] : _phase[i - 1];
            var next = i == b ? _base[i] : _phase[i];
            if ((prior & next) != 0 && (_base[i - 1] & _base[i]) == 0) return false;
        }
        return true;
    }

    private bool FastEnough(int a, int b, bool allowSlow)
    {
        var count = 0;
        var unit = double.PositiveInfinity;
        for (var i = Math.Max(a, 1); i <= b && i < _count; i++)
        {
            if (!_free[i - 1] || !_free[i]) continue;
            if (_gap[i] <= _reset) return true;
            // 中档只接管有换手需求的快拍，避免附点节奏把整串慢单点带成交替。
            if (allowSlow && _gap[i] <= MaxStep + Epsilon && ++count >= 2) return true;
            unit = Math.Min(unit, _gap[i]);
        }
        if (count == 0) return false;
        bool Follows(int i) => Multiple(_gap[i], unit) && Advances(i, unit);
        var left = a;
        var right = b;
        while (left > 0 && _free[left - 1] && Follows(left)) left--;
        while (right < _count && _free[right] && Follows(right)) right++;
        if (right - left < 4) return false;
        var beats = 0;
        for (var i = left + 1; i < right; i++)
            if (Close(_gap[i], unit) && ++beats >= 2) return true;
        return false;
    }

    private bool? CompareAnchors(int a, int b)
    {
        int Find(int start, int direction)
        {
            for (var i = start; i >= 0 && i < _count && _free[i] && _base[i] == _phase[i]; i += direction)
                if (_base[i] == J) return i;
            return -1;
        }
        var l = Find(a - 1, -1);
        var r = Find(b, 1);
        if (l < 0 || r < 0) return null;
        var ll = Find(l - 1, -1);
        var rr = Find(r + 1, 1);
        if (ll < 0 || rr < 0) return null;
        var before = _steps[l].Time - _steps[ll].Time;
        var after = _steps[rr].Time - _steps[r].Time;
        if (before < _reset || before > 2 * _reset || !Close(before, after)) return null;
        var fast = false;
        for (var i = ll + 1; i <= rr; i++) fast |= _gap[i] <= _reset;
        if (!fast) return null;
        var pulse = (before + after) / 2;
        bool OnBeat(int[] keys)
        {
            var last = _steps[l].Time;
            for (var i = a; i < b; i++)
            {
                if (keys[i] != J) continue;
                if (!Multiple(_steps[i].Time - last, pulse)) return false;
                last = _steps[i].Time;
            }
            return Multiple(_steps[r].Time - last, pulse);
        }
        var original = OnBeat(_base);
        var candidate = OnBeat(_phase);
        return original == candidate ? null : candidate;
    }
}
