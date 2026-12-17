using System;

namespace RhythmHint.Core;

internal sealed partial class BeatAccent
{
    // 横向主拍之间，竖直落点踩在奇数分拍上，中间的同手直线跨偶数分拍。
    // 用原谱时差复核完整进出段，不能只凭某一砖刚好竖直就换手。
    private void FollowOffbeats(bool oppositeChords)
    {
        foreach (var (start, end) in Runs(i => _steps[i].Axis == TrackAxis.Vertical))
        {
            if (start == 0 || end == _count || _steps[end].Axis != TrackAxis.Horizontal || !OffbeatClock(start, end)) continue;
            var ok = true;
            for (var i = start; i < end; i++)
            {
                var chord = !oppositeChords && _steps[i].Merged && _chosen[i] == (J | K);
                if (!Tap(i) && !chord) { ok = false; break; }
            }
            if (!ok) continue;

            // 短间隔进出时，原有的交替不能截断。只接已有的副手，或连同收尾的主拍一起换。
            if (_gap[start] <= _reset && _chosen[start] != F) continue;
            var includeReturn = _gap[end] <= _reset;
            if (includeReturn && (!Tap(end) || _gap[end + 1] <= _reset)) continue;
            TryPhrase(start, includeReturn ? end + 1 : end, i => i == end ? J : _steps[i].Merged ? D | F : F);
        }
        ConnectPickups();
    }

    // 合并双押按第一砖计时，后一小角度会占掉下一个转角的一部分。
    private int QuarterSteps(int i)
    {
        if (!(_steps[i].Speed > 0)) return 0;
        var angle = _steps[i].Angle;
        var beats = (int)Math.Round(angle / 90);
        if (beats < 1 || beats > 4) return 0;
        var remainder = beats * 90 - angle;
        return Math.Abs(remainder) < .5 || (_steps[i - 1].Merged && remainder is > 0 and <= 30.1) ? beats : 0;
    }

    private bool OffbeatClock(int start, int end)
    {
        var entry = QuarterSteps(start);
        var elapsed = _gap[start];
        if (_steps[start - 1].Axis != TrackAxis.Horizontal)
        {
            // 两个等时斜角只给出可能的弱起。等待下一个竖直落点证实周期，单次折返不换手。
            if (end - start < 2 || start < 2 || _steps[start - 2].Axis != TrackAxis.Horizontal
                || _steps[start - 1].Axis != TrackAxis.None || !_steps[start - 1].Contiguous || !_steps[start].Contiguous
                || !Close(_gap[start - 1], _gap[start]) || !SameSpeed(start, start - 1)
                || !AtAngle(start - 1, 135) || !AtAngle(start, 135)) return false;
            entry = 3;
            elapsed += _gap[start - 1];
        }
        if (entry % 2 != 1 || (_gap[start] <= _reset && _gap[end] <= _reset)) return false;
        var unit = elapsed / entry;
        if (unit <= Epsilon || unit > .3 + Epsilon) return false;
        // 主手整拍占两个分拍。慢直线自己已走完四个主手周期时，不能只靠远处的横向落点
        // 把整个长句交给副手。真正的快速交替或已有多押仍按各自的动作判断。
        var longStraight = _steps[end - 1].Time - _steps[start].Time >= 8 * unit - Epsilon;
        if (longStraight)
        {
            var independent = true;
            for (var i = start; i < end; i++) independent &= _base[i] == J && (i == start || _gap[i] > _reset);
            if (independent) return false;
        }
        for (var i = start + 1; i <= end; i++)
        {
            var n = QuarterSteps(i);
            if (n == 0 || n % 2 != (i == end ? 1 : 0)) return false;
            if (i == end && _gap[i] > 4 * unit)
            {
                var ticks = Math.Round(_gap[i] / unit);
                if (ticks % 2 == 1 && Close(_gap[i], ticks * unit)) continue;
            }
            if (!Close(_gap[i], n * unit)) return false;
        }

        if (end == start + 1 && !_steps[start - 1].Merged && !_steps[start].Merged)
        {
            if (!SameSpeed(start, start - 1) || !SameSpeed(end, start)
                || (end + 1 < _count && Close(_gap[end + 1], unit) && !SameSpeed(end + 1, end))) return false;
            // 快串出来主手正按原周期落拍，此时短促的一次折返不打断主手。
            if (start >= 3 && _chosen[start - 2] == J && _chosen[start - 1] == J && _chosen[start - 3] == F
                && Close(_gap[start - 1], unit) && Close(2 * _gap[start - 2], unit)) return false;
        }

        // 慢速转角需要相邻整拍或已建立的交替作证，孤立慢直线仍交给时间分组。
        if (unit <= MaxStep + Epsilon || entry == 3 || Close(_gap[start - 1], 2 * unit) || Close(_gap[end + 1], 2 * unit)) return true;
        return start >= 2 && _chosen[start - 2] == F && _chosen[start - 1] == J && Close(_gap[start - 1], unit);
    }

    // 在已确认的节奏两端补齐弱起或收尾。斜线与直线本身不能单独决定用哪只手。
    private void ConnectPickups()
    {
        for (var i = 1; i + 2 < _count; i++)
        {
            if (_chosen[i] != J || !Tap(i) || _chosen[i + 1] != J || _steps[i + 1].Axis != TrackAxis.Horizontal) continue;
            var unit = _gap[i + 1];
            if (_steps[i].Axis == TrackAxis.None && unit > _reset && unit <= MaxStep + Epsilon
                && AtAngle(i + 1, 45) && ConfirmedReturn(i + 1, unit))
            {
                // 从下一个稳定的主拍向前数。每个 45° 对应一格，奇数格落在副手。
                var first = i + 1;
                for (var k = i; k > 0 && Tap(k) && _steps[k].Axis != TrackAxis.Horizontal; k--)
                {
                    var ticks = Math.Round(_steps[k].Angle / 45);
                    if (!(ticks > 0) || !AtAngle(k, ticks * 45) || !Close(_gap[k], ticks * unit)) break;
                    first = k;
                    if (ticks > 1) break;
                }
                if (first <= i)
                    TryPhrase(first, i + 1, k => (i - k) % 2 == 0 && _steps[k].Axis == TrackAxis.None ? F : _chosen[k]);
            }
            else if (i >= 4 && _chosen[i - 1] == J && _chosen[i - 2] == F && _chosen[i - 3] == J && _chosen[i - 4] == F)
            {
                var prior = _gap[i - 1];
                if (!Close(_gap[i - 2], prior) || !Close(_gap[i - 3], prior) || !Close(_gap[i], unit)) continue;
                // 交替进入加倍细分，或经两个附点接回主手，两边都应踩准原拍点。
                var faster = Close(unit, prior) && Close(2 * _gap[i + 2], prior) && _chosen[i + 2] == F;
                var dotted = _steps[i].Axis == TrackAxis.None && Close(unit, 3 * prior) && Close(_gap[i + 2], 2 * prior);
                if (faster || dotted) TryPhrase(i, i + 1, _ => F);
            }
        }
    }

    private bool ConfirmedReturn(int first, double unit)
    {
        var i = first + 1;
        if (Close(_gap[i], 2 * unit) && _chosen[i] == J) i++;
        return i + 1 < _count && _chosen[i] == F && _chosen[i + 1] == J
            && Close(_gap[i], 3 * unit) && Close(_gap[i + 1], unit);
    }
}
