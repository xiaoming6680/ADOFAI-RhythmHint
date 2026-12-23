using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    // 一次换手以内的动作。行数和需要的手指数不同，例如 [KL] J 是两行、三指。
    private readonly record struct RollGroup(int Start, int End, int Fingers, bool Restart = false);

    private static void ApplyPulseRolls(List<PlannedNote> notes, IReadOnlyList<TileHit> hits,
        KeyLayout layout, FingeringOptions o, int[] masks)
    {
        var groups = new List<RollGroup>();
        // 只试排轨道位。检查通过才修改本次规划的行，不为候选再建一整段音符和有序字典。
        var proposed = new int[notes.Count];
        var before = new double[layout.Count];
        var after = new double[layout.Count];
        var heldUntil = double.NegativeInfinity;
        var hit = 0;
        for (var start = 0; start < notes.Count;)
        {
            var end = start + 1;
            while (end < notes.Count && notes[end].Time - notes[end - 1].Time <= o.ResetWindow + Epsilon) end++;

            // 检查原砖而非只看显示的行。上一句的长按可能仍占键，合押也可能隐藏原生多击。
            var first = hit;
            var ordinary = heldUntil < notes[start].Time - Epsilon;
            while (hit < hits.Count && hits[hit].TileIndex <= notes[end - 1].LastTileIndex)
            {
                var h = hits[hit++];
                ordinary &= h.HoldSeconds == 0 && !h.Multitap && h.Taps == 1;
                if (h.HoldSeconds > 0) heldUntil = Math.Max(heldUntil, h.Time + h.HoldSeconds);
            }

            if (ordinary && end - start >= 2)
            {
                var applied = TryRollGroups(notes, start, end, hits, first, layout, o, masks, groups, out var hand)
                    && TryCommit(start, end, hand);
                // 不规则的头尾、突然加花或一手放不下的段落，不应打乱前后已经稳定的三轮、二轮。
                if (!applied)
                {
                    for (var i = start; i + 16 <= end;)
                    {
                        var next = CollectLocalRolls(notes, i, end, layout, o, groups);
                        if (groups.Count >= 8 && !TryCommit(i, next, 1)) TryCommit(i, next, 0);
                        i = next;
                    }
                }
            }
            start = end;
        }

        bool TryCommit(int start, int end, int hand)
        {
            foreach (var group in groups)
            {
                if (group.Restart) hand = 1;
                var used = 0;
                for (var i = group.Start; i < group.End; i++)
                {
                    var mask = 0;
                    for (var j = 0; j < notes[i].Lanes.Count; j++, used++)
                        mask |= 1 << layout.Lane(hand, o.OuterRoll ? group.Fingers - 1 - used : used);
                    proposed[i] = mask;
                }
                hand = 1 - hand;
            }

            if (!KeepsRecovery(notes, start, end, masks, proposed, before, after, RecoveryWindow(o))
                || !KeepsNeighboursConnected(notes, start, end, masks, proposed)) return false;
            for (var i = start; i < end; i++)
            {
                if (masks[i] == proposed[i]) continue;
                masks[i] = proposed[i];
                var lanes = notes[i].Lanes;
                lanes.Clear();
                for (var lane = 0; lane < layout.Count; lane++)
                    if ((masks[i] & (1 << lane)) != 0) lanes[lane] = 0;
            }
            return true;
        }
    }

    // 从连续的 1/4、1/4、1/2 格定位三轮。允许半格的二轮与均分的四轮穿插，
    // 至少八格、有三次三轮才采用。每次向前跳过已检查的格子，长串也只线性扫描。
    private static int CollectLocalRolls(List<PlannedNote> notes, int start, int end, KeyLayout layout,
        FingeringOptions o, List<RollGroup> groups)
    {
        groups.Clear();
        var step = notes[start + 3].Time - notes[start].Time;
        if (step <= o.ResetWindow / 2 + Epsilon || step > o.ResetWindow + Epsilon
            || !At(start + 1, notes[start].Time + step / 4) || !At(start + 2, notes[start].Time + step / 2))
            return start + 1;

        var triples = 0;
        var i = start;
        while (i < end && !notes[i].IsChord)
        {
            var anchor = notes[i].Time;
            var next = i + 1;
            if (At(next, anchor + step / 4)) next++;
            if (!At(next, anchor + step / 2)) break;
            next++;
            if (At(next, anchor + step * .75)) next++;
            var width = next - i;
            if (width > layout.FingersPerHand ||
                (next < end && notes[next].Time < anchor + step - PulseTolerance)) break;
            if (width == 3) triples++;
            groups.Add(new RollGroup(i, next, width));
            i = next;
            if (!At(i, anchor + step)) break;
        }
        if (triples < 3) groups.Clear();
        return Math.Max(start + 1, i);

        bool At(int index, double expected) => index < end && !notes[index].IsChord
            && Math.Abs(notes[index].Time - expected) <= PulseTolerance;
    }

    // 一句本身的轮指没有问题，也可能把相邻乐句的末音或首音孤立在两侧外指之间。
    private static bool KeepsNeighboursConnected(List<PlannedNote> notes, int start, int end, int[] masks, int[] proposed)
    {
        if (start >= 2 && LosesLink(start - 1, start - 2, start)) return false;
        if (end + 1 < notes.Count && LosesLink(end, end + 1, end - 1)) return false;
        return true;

        bool LosesLink(int i, int outside, int inside)
        {
            if (notes[i].Time - notes[i - 1].Time > LayoutStats.DefaultLinkGap
                || notes[i + 1].Time - notes[i].Time > LayoutStats.DefaultLinkGap) return false;
            var adjacent = masks[i] | (masks[i] << 1) | (masks[i] >> 1);
            return (adjacent & masks[inside]) != 0 && (adjacent & (masks[outside] | proposed[inside])) == 0;
        }
    }

    // 半格二轮后隔一手再落主指，回指间隔是 1.5 格。格长至少 R/2。
    private static double RecoveryWindow(FingeringOptions o) => Math.Min(o.JackWindow, o.ResetWindow * .75);

    private static bool KeepsRecovery(List<PlannedNote> notes, int start, int end, int[] masks, int[] proposed,
        double[] before, double[] after, double window)
    {
        for (var i = 0; i < before.Length; i++) before[i] = after[i] = double.NegativeInfinity;
        // 只换一段手序时，两头的短回指也要算。段外保持原来的轨道。
        var first = start;
        while (first > 0 && notes[start].Time - notes[first - 1].Time < window) first--;
        for (var i = first; i < notes.Count && (i < end || notes[i].Time - notes[end - 1].Time < window); i++)
        {
            var next = i >= start && i < end ? proposed[i] : masks[i];
            if (Rest(notes[i].Time, next, after) + Epsilon < Rest(notes[i].Time, masks[i], before)) return false;
        }
        return true;

        double Rest(double time, int mask, double[] last)
        {
            var rest = window;
            for (var lane = 0; mask != 0; mask >>= 1, lane++)
            {
                if ((mask & 1) == 0) continue;
                rest = Math.Min(rest, time - last[lane]);
                last[lane] = time;
            }
            return rest;
        }
    }

    private static bool TryRollGroups(List<PlannedNote> notes, int start, int end, IReadOnlyList<TileHit> hits,
        int first, KeyLayout layout, FingeringOptions o, int[] masks, List<RollGroup> groups, out int hand)
    {
        hand = FirstHand(masks[start], layout);
        var half = o.ResetWindow / 2;
        var gap = notes[start + 1].Time - notes[start].Time;
        if (gap <= Epsilon) return false;

        groups.Clear();
        if (end - start == 2 && gap <= half + Epsilon && !notes[start].IsChord && !notes[start + 1].IsChord)
        {
            // 普通二轮保留中间两指，即使上一拍刚用过主指。
            groups.Add(new RollGroup(start, end, 2));
            return true;
        }

        if (end - start is 3 or 4 && gap <= half + Epsilon
            && IsShortTriple(notes, start, end, hits, first, o.ResetWindow))
        {
            groups.Add(new RollGroup(start, start + 3, 3));
            // 从三轮的起点算，下一拍已经是新的主手单点。
            if (end - start == 4) groups.Add(new RollGroup(start + 3, end, 1, Restart: true));
            hand = 1;
            return true;
        }

        if (end - start >= 2 * (3 + 4) && gap <= half + Epsilon
            && (TryThreePartRoll(notes, start, end, gap, half, groups)
                || TryThreePartRoll(notes, start, end, 2 * gap, half, groups)))
        {
            hand = 1;
            return true;
        }

        // 第一手最多占满一侧的手指。只需试这几个起点，不依赖起始 BPM，允许谱内变速。
        for (var next = start + 1; next < end && next - start <= layout.FingersPerHand; next++)
        {
            var step = notes[next].Time - notes[start].Time;
            if (step <= half + Epsilon) continue;
            if (step > o.ResetWindow + Epsilon) break;
            if (TryEvenRoll(notes, start, end, step, layout, o, masks, groups, ref hand)) return true;
        }
        return false;
    }

    private static int FirstHand(int mask, KeyLayout layout) => (mask & ((1 << layout.FingersPerHand) - 1)) == 0 ? 1 : 0;

    private static bool IsShortTriple(List<PlannedNote> notes, int start, int end, IReadOnlyList<TileHit> hits,
        int first, double reset)
    {
        for (var i = start; i < end; i++)
            if (notes[i].IsChord) return false;
        var a = hits[first + 1];
        var b = hits[first + 2];
        var gap = b.Time - a.Time;
        return a.Angle > 0 && a.Angle <= 30 + AngleTolerance && Math.Abs(a.Angle - b.Angle) <= AngleTolerance
            && gap <= reset / 2 + Epsilon && MatchesInterval(gap, a.Time - hits[first].Time)
            && b.Time - hits[first].Time > TripleSpan + 2 * Epsilon
            && (end - start == 3 || notes[start + 3].Time - hits[first].Time > reset + Epsilon);
    }

    // 每格四次双押时，8K 能用八指轮完一格。每格两次但回指时间不够时，
    // 也可以将相邻的两格连起来排。必须准确接回原拍点，保留每次双押的两根手指和时间。
    private static int DoubleRunLength(List<PlannedNote> notes, int start, int end, double step, bool linkTwo)
    {
        var anchor = notes[start].Time;
        if (Math.Abs(notes[start + 1].Time - anchor - step / 2) <= PulseTolerance)
        {
            if (linkTwo && Matches(4, step / 2)) return 4;
            return Matches(2, step / 2) ? 2 : 0;
        }
        return Matches(4, step / 4) ? 4 : 0;

        bool Matches(int count, double gap)
        {
            if (end - start < count) return false;
            for (var j = 1; j < count; j++)
            {
                if (notes[start + j].Lanes.Count != 2 ||
                    Math.Abs(notes[start + j].Time - anchor - j * gap) > PulseTolerance) return false;
            }
            return start + count == end || Math.Abs(notes[start + count].Time - anchor - count * gap) <= PulseTolerance;
        }
    }

    // 每组只用一只手，从外向内连续占指。[L;] K J → D F 与 [KL] J → D F 的换手点相同。
    private static bool TryEvenRoll(List<PlannedNote> notes, int start, int end, double step,
        KeyLayout layout, FingeringOptions o, int[] masks, List<RollGroup> groups, ref int hand)
    {
        groups.Clear();
        var chordBalance = 0;
        var wide = false;
        var hasRoll = false;
        var mixed = false;
        var splitFour = false;
        var sameHands = true;
        for (var i = start; i < end;)
        {
            var anchor = notes[i].Time;
            var width = notes[i].Lanes.Count;
            var next = i + 1;
            if (width == 2 && next < end && notes[next].Lanes.Count == 2
                && notes[next].Time - anchor < step - PulseTolerance)
            {
                var four = layout.FingersPerHand == 4;
                var parts = DoubleRunLength(notes, i, end, step, four && step < RecoveryWindow(o));
                if (parts == 0) return false;
                var pairs = parts == 4 && four ? 2 : 1;
                for (var j = 0; j < parts; j += pairs)
                    groups.Add(new RollGroup(i + j, i + j + pairs, pairs * 2));
                mixed = true;
                i += parts;
                continue;
            }
            while (next < end && notes[next].Time - anchor < step - PulseTolerance)
            {
                var gap = notes[next].Time - notes[next - 1].Time;
                if (gap <= Epsilon || gap > o.ResetWindow / 2 + Epsilon || notes[next].IsChord) return false;
                width += notes[next++].Lanes.Count;
                if (width > 4) return false;
            }
            if (next < end && Math.Abs(notes[next].Time - anchor - step) > PulseTolerance) return false;
            if (width > layout.FingersPerHand)
            {
                // 6K 的三轮中偶尔插入均分四连，只将这四个单点拆成两手二轮。
                if (next - i != 4) return false;
                for (var j = 1; j < 4; j++)
                    if (Math.Abs(notes[i + j].Time - anchor - j * step / 4) > PulseTolerance) return false;
                groups.Add(new RollGroup(i, i + 2, 2));
                groups.Add(new RollGroup(i + 2, next, 2));
                mixed = splitFour = true;
                i = next;
                continue;
            }
            if (notes[i].IsChord) chordBalance += (groups.Count % 2 == 0 ? 1 : -1) * (notes[i].Lanes.Count - 1);
            hasRoll |= next > i + 1;
            wide |= width >= 3 && next > i + 1;
            // 同为三指也可能是密集三轮后留空半格。最后一格不完整，不能单独作为变宽的证据。
            mixed |= notes[i].IsChord || (next < end && ((groups.Count > 0 && groups[0].Fingers != width)
                || (width >= 3 && notes[next - 1].Time - anchor <= step / 2 + PulseTolerance)));
            var expected = (hand + groups.Count) % 2;
            for (var j = i; j < next; j++)
                sameHands &= FirstHand(masks[j], layout) == expected;
            groups.Add(new RollGroup(i, next, width));
            i = next;
        }

        // 没有宽度变化或多押作参照时，等距快速直线仍两两轮指，不猜三轮或四轮。
        if (!hasRoll || groups.Count < 3 || (splitFour && !wide) || (!mixed && (wide || !sameHands))) return false;
        // 只有二轮时保留底稿的起手，但允许按反复出现的拍点修正中途错位。
        if (wide)
        {
            hand = chordBalance < 0 ? 0 : 1;
            if (o.ChordsOnOtherHand && chordBalance != 0) hand = 1 - hand;
        }
        return true;
    }

    // 三等分的一个周期：第一份可再细分为两下，后两份合为另一手的二轮。
    // 两种起手都要反复出现，排除普通等距快串和偶然一次加花。
    private static bool TryThreePartRoll(List<PlannedNote> notes, int start, int end,
        double unit, double half, List<RollGroup> groups)
    {
        if (unit <= half / 2 + Epsilon || unit > half + Epsilon) return false;
        groups.Clear();
        var singles = 0;
        var pairs = 0;
        for (var i = start; i < end;)
        {
            if (notes[i].IsChord) return false;
            var pair = i + 1 < end && MatchesInterval(notes[i + 1].Time - notes[i].Time, unit / 2);
            var next = i + (pair ? 2 : 1);
            if (pair && notes[i + 1].IsChord) return false;
            groups.Add(new RollGroup(i, next, next - i));
            if (next == end) break;
            if (next + 1 >= end || notes[next].IsChord || notes[next + 1].IsChord
                || !MatchesInterval(notes[next].Time - notes[i].Time, unit)
                || !MatchesInterval(notes[next + 1].Time - notes[next].Time, unit)
                || (next + 2 < end && !MatchesInterval(notes[next + 2].Time - notes[next + 1].Time, unit))) return false;
            if (pair) pairs++;
            else singles++;
            groups.Add(new RollGroup(next, next + 2, 2));
            i = next + 2;
        }
        return singles >= 2 && pairs >= 2;
    }
}
