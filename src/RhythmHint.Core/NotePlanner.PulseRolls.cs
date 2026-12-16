using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    // 一次换手以内的动作。行数和需要的手指数不同，例如 [KL] J 是两行、三指。
    private readonly record struct RollGroup(int Start, int End, int Fingers, bool Restart = false);

    private static void ApplyPulseRolls(List<PlannedNote> notes, IReadOnlyList<TileHit> hits,
        KeyLayout layout, FingeringOptions o)
    {
        var groups = new List<RollGroup>();
        var proposed = new List<PlannedNote>();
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

            if (ordinary && end - start >= 2 && TryRollGroups(notes, start, end, hits, first, layout, o, groups, out var hand))
            {
                proposed.Clear();
                foreach (var group in groups)
                {
                    if (group.Restart) hand = 1;
                    var used = 0;
                    for (var i = group.Start; i < group.End; i++)
                    {
                        var old = notes[i];
                        var next = new PlannedNote(old.TileIndex, old.Time) { LastTileIndex = old.LastTileIndex };
                        for (var j = 0; j < old.Lanes.Count; j++, used++)
                            next.Lanes[layout.Lane(hand, o.OuterRoll ? group.Fingers - 1 - used : used)] = 0;
                        proposed.Add(next);
                    }
                    hand = 1 - hand;
                }

                // 半格二轮后隔一手再落主指，回指间隔是 1.5 格。格长至少 R/2。
                // 更短的回指逐行检查，避免用整句的改善掩盖局部新增的急回指。
                var window = Math.Min(o.JackWindow, o.ResetWindow * .75);
                if (KeepsRecovery(notes, start, proposed, layout.Count, window)
                    && KeepsNeighboursConnected(notes, start, end, proposed))
                    for (var i = start; i < end; i++) notes[i] = proposed[i - start];
            }

            start = end;
        }
    }

    // 一句本身的轮指没有问题，也可能把相邻乐句的末音或首音孤立在两侧外指之间。
    private static bool KeepsNeighboursConnected(List<PlannedNote> notes, int start, int end, List<PlannedNote> proposed)
    {
        if (start >= 2 && Isolated(notes[start - 2], notes[start - 1], proposed[0])
            && LayoutStats.Distance(notes[start - 1], notes[start]) < 2) return false;
        if (end + 1 < notes.Count && Isolated(proposed[proposed.Count - 1], notes[end], notes[end + 1])
            && LayoutStats.Distance(notes[end - 1], notes[end]) < 2) return false;
        return true;

        static bool Isolated(PlannedNote a, PlannedNote b, PlannedNote c) =>
            b.Time - a.Time <= LayoutStats.DefaultLinkGap && c.Time - b.Time <= LayoutStats.DefaultLinkGap
            && LayoutStats.Distance(a, b) >= 2 && LayoutStats.Distance(b, c) >= 2;
    }

    private static bool KeepsRecovery(List<PlannedNote> notes, int start, List<PlannedNote> proposed, int keys, double window)
    {
        var before = new double[keys];
        var after = new double[keys];
        for (var i = 0; i < keys; i++) before[i] = after[i] = double.NegativeInfinity;
        for (var i = 0; i < proposed.Count; i++)
            if (Rest(proposed[i], after) + Epsilon < Rest(notes[start + i], before)) return false;
        return true;

        double Rest(PlannedNote note, double[] last)
        {
            var rest = window;
            foreach (var lane in note.Lanes.Keys)
            {
                rest = Math.Min(rest, note.Time - last[lane]);
                last[lane] = note.Time;
            }
            return rest;
        }
    }

    private static bool TryRollGroups(List<PlannedNote> notes, int start, int end, IReadOnlyList<TileHit> hits,
        int first, KeyLayout layout, FingeringOptions o, List<RollGroup> groups, out int hand)
    {
        hand = layout.HandOf(notes[start].Lanes.Keys.First());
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

        // 外轮是内轮整串倒过来（见 BuildTimeActions）：把这一句倒着分组，再翻回来，每只手的轮指收在拍点上，多出来的一下在开头。
        if (!o.OuterRoll) return TryOutwardGroups(notes, start, end, layout, o, groups, ref hand);
        return TryPulseGroups(notes, start, end, layout, o, groups, ref hand);
    }

    private static bool TryOutwardGroups(List<PlannedNote> notes, int start, int end, KeyLayout layout, FingeringOptions o,
        List<RollGroup> groups, ref int hand)
    {
        var reversed = new List<PlannedNote>(end - start);
        var hasChord = false;
        for (var i = end - 1; i >= start; i--)
        {
            var note = new PlannedNote(notes[i].TileIndex, -notes[i].Time) { LastTileIndex = notes[i].LastTileIndex };
            foreach (var lane in notes[i].Lanes) note.Lanes.Add(lane.Key, lane.Value);
            reversed.Add(note);
            hasChord |= note.IsChord;
        }

        var last = layout.HandOf(reversed[0].Lanes.Keys.First());
        if (!TryPulseGroups(reversed, 0, reversed.Count, layout, o, groups, ref last)) return false;
        var wide = groups.Exists(g => g.Fingers >= 3 && g.End > g.Start + 1);
        // 只有二轮时保留底稿的起手。有三轮、四轮时从主手起，有多押就让多押留在倒着算时选的那只手。
        if (wide) hand = hasChord ? (last + groups.Count - 1) % 2 : 1;
        groups.Reverse();
        for (var i = 0; i < groups.Count; i++)
            groups[i] = groups[i] with { Start = end - groups[i].End, End = end - groups[i].Start };
        return true;
    }

    private static bool TryPulseGroups(List<PlannedNote> notes, int start, int end, KeyLayout layout, FingeringOptions o,
        List<RollGroup> groups, ref int hand)
    {
        var half = o.ResetWindow / 2;
        var gap = notes[start + 1].Time - notes[start].Time;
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
            if (TryEvenRoll(notes, start, end, step, layout, o, groups, ref hand)) return true;
        }
        return false;
    }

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

    // 每格只用一只手，从外向内连续占指。[L;] K J → D F 与 [KL] J → D F 的换手点相同。
    private static bool TryEvenRoll(List<PlannedNote> notes, int start, int end, double step,
        KeyLayout layout, FingeringOptions o, List<RollGroup> groups, ref int hand)
    {
        groups.Clear();
        var chordBalance = 0;
        var wide = false;
        var hasRoll = false;
        var mixed = false;
        var sameHands = true;
        for (var i = start; i < end;)
        {
            var anchor = notes[i].Time;
            var width = notes[i].Lanes.Count;
            var next = i + 1;
            while (next < end && notes[next].Time - anchor < step - PulseTolerance)
            {
                var gap = notes[next].Time - notes[next - 1].Time;
                if (gap <= Epsilon || gap > o.ResetWindow / 2 + Epsilon || notes[next].IsChord) return false;
                width += notes[next++].Lanes.Count;
                if (width > layout.FingersPerHand) return false;
            }
            if (next < end && Math.Abs(notes[next].Time - anchor - step) > PulseTolerance) return false;
            if (width > layout.FingersPerHand) return false;
            if (notes[i].IsChord) chordBalance += (groups.Count % 2 == 0 ? 1 : -1) * (notes[i].Lanes.Count - 1);
            hasRoll |= next > i + 1;
            wide |= width >= 3 && next > i + 1;
            // 同为三指也可能是密集三轮后留空半格。最后一格不完整，不能单独作为变宽的证据。
            mixed |= notes[i].IsChord || (next < end && ((groups.Count > 0 && groups[0].Fingers != width)
                || (width >= 3 && notes[next - 1].Time - anchor <= step / 2 + PulseTolerance)));
            var expected = (hand + groups.Count) % 2;
            for (var j = i; j < next; j++)
                sameHands &= layout.HandOf(notes[j].Lanes.Keys.First()) == expected;
            groups.Add(new RollGroup(i, next, width));
            i = next;
        }

        // 没有宽度变化或多押作参照时，等距快速直线仍两两轮指，不猜三轮或四轮。
        if (!hasRoll || groups.Count < 3 || (!mixed && (wide || !sameHands))) return false;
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
