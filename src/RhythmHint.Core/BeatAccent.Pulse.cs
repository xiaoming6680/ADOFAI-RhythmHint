using System;

namespace RhythmHint.Core;

internal sealed partial class BeatAccent
{
    private void ApplyPulseLinks(FingeringOptions options)
    {
        var high = options.Accent == AccentStrength.High;
        FinishAlternation(high);
        if (high)
        {
            if (options.UseRoll) RollSplitCorners(options.OuterRoll);
            FollowOffbeats(options.ChordsOnOtherHand);
        }
        if (options.UseRoll) AlignRollRun(options.OuterRoll);
    }

    // 原有轮指的两个键和已接好的拆拍都不能抽出来单改。
    private bool Single(int i) => _chosen[i] is J or F
        && (i + _partner < 0 || i + _partner >= _count || _chosen[i + _partner] is not (D or K));

    private bool Tap(int i) => _free[i] && Single(i);

    // 缺失角度用 NaN 表示，只有明确测得的角度才可作为转向证据。
    private bool AtAngle(int i, double angle) => Math.Abs(_steps[i].Angle - angle) <= .5;

    // 句尾长按和它之前的一音在普通换手判定里一起锁定。这里只能随完整交替串换手。
    private bool CanFinish(int i) => Single(i) && (_free[i] || _steps[i].TerminalHold > 0
        || (_unheld[i] && i + 1 < _count && _steps[i + 1].TerminalHold > 0));

    // 新提案按整个动作提交。连同两端、隔音回指一起检查，任一冲突则原样保留。
    private bool TryPhrase(int start, int end, Func<int, int> proposed)
    {
        for (var i = start; i < end; i++)
        {
            var mask = proposed(i);
            if (mask == _chosen[i]) continue;
            if (!_unheld[i] && (i != end - 1 || _steps[i].TerminalHold <= 0)) return false;
            for (var k = i - 1; k >= 0 && _steps[i].Time - _steps[k].Time < _jack - Epsilon; k--)
                if ((mask & (k < start ? _chosen[k] : proposed(k))) != 0) return false;
            for (var k = i + 1; k < _count && _steps[k].Time - _steps[i].Time < _jack - Epsilon; k++)
                if ((mask & (k >= end ? _chosen[k] : proposed(k))) != 0) return false;
        }
        for (var i = start; i < end; i++) _chosen[i] = proposed(i);
        return true;
    }

    // 短、长、短的尾部，长间隔跨过两个分拍。延续相位可让后面的主手接在整拍上。
    private void FinishAlternation(bool high)
    {
        for (var i = 2; i + 2 < _count; i++)
        {
            var tick = _gap[i + 1];
            if (tick <= _reset / 2 || tick > _reset || !Close(_gap[i], 2 * tick)
                || !Close(_gap[i - 1], tick) || !Tap(i)) continue;
            var end = i + 1;
            while (end < _count && Close(_gap[end], tick) && CanFinish(end)) end++;
            var length = end - i;
            if (end == _count || length < 2 || length % 2 != 0 || _gap[end] < 1.96 * tick || !Tap(end)) continue;
            if (_steps[end - 1].TerminalHold > 0 && length < 4) continue;

            var corner = _steps[i - 1].Axis == TrackAxis.Vertical && _steps[i].Axis == TrackAxis.Vertical
                && _steps[end - 1].Axis == TrackAxis.Horizontal && _steps[end].Axis == TrackAxis.Horizontal;
            var continues = end + 2 < _count && Close(_gap[end], 2 * tick)
                && Close(_gap[end + 1], tick) && Close(_gap[end + 2], 2 * tick);
            var repeated = length >= 4 && i >= 4 && Close(_gap[i - 2], 2 * tick) && Close(_gap[i - 3], tick)
                && _chosen[i - 2] == J && _chosen[i - 1] == F;
            if (!corner && !repeated) continue;
            if (!high && (continues || _chosen[end] != J || (length == 2 && Close(_gap[end + 1], tick)))) continue;
            if (high && corner)
            {
                var matched = true;
                for (var k = i; k < end; k++)
                    matched &= _steps[k].Axis == ((k - i) % 2 == 0 ? TrackAxis.Vertical : TrackAxis.Horizontal);
                if (!matched) continue;
            }
            // 高力度还要接回下一个同相位的短长拍，不能只翻转中间的快串。
            var stop = end;
            if (high && corner && _chosen[end] == F && end + 1 < _count && Tap(end + 1)
                && _steps[end + 1].Axis == TrackAxis.Vertical && Close(_gap[end + 1], tick))
                stop += 2;
            TryPhrase(i, stop, k => k >= end ? OnAxis(k) : (k - i) % 2 == 0 ? F : J);
            i = end - 1;
        }
    }

    // 两个半步合成一次直角转向，首音是这一拍的起点。只滚进转角的手，下一拍换手。
    private void RollSplitCorners(bool outerFirst)
    {
        for (var i = 1; i + 3 < _count; i++)
        {
            var half = _gap[i + 1];
            if (half <= _reset / 2 || half > _reset || !Close(_gap[i + 2], half)
                || !Close(_gap[i + 3], 2 * half) || !(Close(_gap[i], 2 * half) || Close(_gap[i], 4 * half))) continue;
            if (!Tap(i) || !Tap(i + 1) || !Tap(i + 2) || !Tap(i + 3)
                || !(_steps[i + 1].Speed > 0) || !SameSpeed(i + 2, i + 1)
                || !_steps[i + 1].Contiguous || !_steps[i + 2].Contiguous
                || !AtAngle(i + 1, 45) || !AtAngle(i + 2, 45)
                || _steps[i].Axis == TrackAxis.None || _steps[i + 2].Axis == TrackAxis.None
                || _steps[i].Axis == _steps[i + 2].Axis) continue;

            var primary = OnAxis(i);
            var secondary = primary == J ? K : D;
            TryPhrase(i, i + 3, k => k == i + 2 ? OnAxis(k) : (k == i) == outerFirst ? secondary : primary);
        }
    }

    // 至少两个完整的双手循环才整组镜像：副手引入，两手轮指，主手收尾。
    // 组内短回指只换手，间隔与次数不变；两侧必须有完整的回指窗口。
    private void AlignRollRun(bool outerFirst)
    {
        const int cycle = 4;
        for (var i = 1; i + 2 * cycle + 1 < _count; i++)
        {
            if (_chosen[i] != J || !Tap(i) || _steps[i].Axis != TrackAxis.Vertical || _gap[i] < _jack - Epsilon) continue;
            var start = i + 1;
            var unit = _gap[start + 1];
            if (unit <= Epsilon || unit > _reset / 2 + Epsilon || !Close(_gap[start], 2 * unit)
                || _steps[start].Axis != TrackAxis.Horizontal) continue;
            var end = start;
            while (end + 1 < _count && Close(_gap[end + 1], unit)) end++;
            if (end - start < 2 * cycle || (end - start) % cycle != 0 || _gap[end + 1] < _jack - Epsilon
                || _steps[end].Axis != TrackAxis.Horizontal || _chosen[end] != F || !Tap(end)) continue;
            var matches = true;
            for (var a = start; a < end; a += 2)
            {
                var left = (a - start) % cycle == 0;
                var primary = left ? F : J;
                var secondary = left ? D : K;
                matches &= _unheld[a] && _unheld[a + 1]
                    && _chosen[a] == (outerFirst ? secondary : primary)
                    && _chosen[a + 1] == (outerFirst ? primary : secondary);
            }
            if (!matches) continue;
            for (var k = i; k <= end; k++)
                _chosen[k] = _chosen[k] switch { F => J, J => F, K => D, _ => K };
            i = end;
        }
    }
}
