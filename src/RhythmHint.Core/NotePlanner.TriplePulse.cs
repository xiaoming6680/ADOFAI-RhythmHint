using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    // 只有完整乐句能按拍长连续二等分、每格起点都有砖时，才用格子确定换手。
    // 这样，三押之间的三轮和四轮各占一手，不会把后面整串的左右手翻转。
    private const double PulseTolerance = .003;
    private readonly record struct PulseSlot(int Start, int Count, bool Chord);

    private static List<PlannedNote> AlignTriplePhrases(List<PlannedNote> notes, IReadOnlyList<TileHit> tiles,
        HashSet<int> triples, KeyLayout layout, FingeringOptions o)
    {
        // 只取处在交替区间 (R/2, R] 的换手周期，更快的谱型保留常规分手结果。
        var step = o.LevelBeat;
        for (var div = 1; div < 64 && step > o.ResetWindow + Epsilon; div *= 2) step /= 2;
        if (!(step > o.ResetWindow / 2 + Epsilon && step <= o.ResetWindow + Epsilon)) return notes;

        var output = new List<PlannedNote>(notes.Count);
        // 乐句之间已经超过 R，代价只比较这一句内的同键回按。
        var window = Math.Min(o.JackWindow, o.ResetWindow);
        var heldUntil = double.NegativeInfinity;
        var row = 0;
        for (var first = 0; first < tiles.Count;)
        {
            var end = first;
            var ordinary = heldUntil < tiles[first].Time - Epsilon;
            var tripleCount = 0;
            do
            {
                var h = tiles[end++];
                if (h.HoldSeconds > 0) heldUntil = Math.Max(heldUntil, h.Time + h.HoldSeconds);
                ordinary &= h.HoldSeconds == 0 && h.Taps == 1 && !h.Multitap;
                if (triples.Contains(h.TileIndex)) tripleCount++;
            }
            while (end < tiles.Count && tiles[end].Time - tiles[end - 1].Time <= o.ResetWindow + Epsilon);

            var startRow = row;
            while (row < notes.Count && notes[row].TileIndex <= tiles[end - 1].TileIndex) row++;
            var saved = output.Count;
            if (!ordinary || tripleCount < 2
                || !TryTriplePulse(tiles, first, end, step, notes, startRow, row, layout, o, output)
                || RepeatCost(output, saved, output.Count, window) > RepeatCost(notes, startRow, row, window) + Epsilon * Epsilon)
            {
                output.RemoveRange(saved, output.Count - saved);
                for (var i = startRow; i < row; i++) output.Add(notes[i]);
            }
            first = end;
        }
        return output;
    }

    // 相比原分组，缩短同一键的休息时间越多，代价按差值平方增长。
    private static double RepeatCost(List<PlannedNote> notes, int start, int end, double window)
    {
        var last = new double[KeyLayout.Eight.Count];
        for (var lane = 0; lane < last.Length; lane++) last[lane] = double.NegativeInfinity;
        var cost = 0d;
        for (var i = start; i < end; i++)
        {
            var note = notes[i];
            foreach (var lane in note.Lanes.Keys)
            {
                var shortfall = window - (note.Time - last[lane]);
                if (shortfall > 0) cost += shortfall * shortfall;
                last[lane] = note.Time;
            }
        }
        return cost;
    }

    private static bool TryTriplePulse(IReadOnlyList<TileHit> hits, int first, int end, double step,
        List<PlannedNote> notes, int row, int endRow, KeyLayout layout, FingeringOptions o, List<PlannedNote> output)
    {
        var slots = new List<PulseSlot>();
        var balance = 0;
        for (var start = first; start < end;)
        {
            var anchor = hits[first].Time + slots.Count * step;
            if (Math.Abs(hits[start].Time - anchor) > PulseTolerance || row >= endRow
                || notes[row].TileIndex != hits[start].TileIndex) return false;
            var next = start + 1;
            while (next < end && hits[next].Time < anchor + step - PulseTolerance)
            {
                var gap = hits[next].Time - hits[next - 1].Time;
                if (gap <= 0 || gap > o.ResetWindow / 2 + Epsilon) return false;
                next++;
            }

            var count = next - start;
            if (count > KeyLayout.Eight.FingersPerHand) return false;
            var before = row;
            while (row < endRow && notes[row].TileIndex <= hits[next - 1].TileIndex) row++;
            if (notes[row - 1].LastTileIndex != hits[next - 1].TileIndex) return false;
            var chord = count > 1 && row == before + 1;
            // 只允许拆开递增三轮开头的短双押（如 30°、60°，时间也逐级翻倍）。
            // 不跨过已有的三押，也不把两个独立双押误作四轮。
            if (!chord && row - before != count
                && !(count == 3 && notes[before].Lanes.Count == 2 && IsRisingRoll(hits, start))) return false;
            if (chord && count == 3) balance += slots.Count % 2 == 0 ? 1 : -1;
            slots.Add(new PulseSlot(start, count, chord));
            start = next;
        }
        if (slots.Count < 4 || row != endRow || !slots.Exists(s => !s.Chord && s.Count >= 3)) return false;
        if (layout.Count == 6 && !FitSixKeys(slots)) return false;

        var hand = balance < 0 ? 0 : 1;
        if (o.ChordsOnOtherHand) hand = 1 - hand;
        foreach (var slot in slots)
        {
            var firstHit = hits[slot.Start];
            if (slot.Chord)
            {
                var note = new PlannedNote(firstHit.TileIndex, firstHit.Time) { LastTileIndex = hits[slot.Start + slot.Count - 1].TileIndex };
                for (var f = 0; f < slot.Count; f++) note.Lanes[layout.Lane(hand, f)] = 0;
                output.Add(note);
            }
            else
            {
                for (var j = 0; j < slot.Count; j++)
                {
                    var h = hits[slot.Start + j];
                    var finger = o.OuterRoll ? slot.Count - 1 - j : j;
                    var note = new PlannedNote(h.TileIndex, h.Time);
                    note.Lanes[layout.Lane(hand, finger)] = 0;
                    output.Add(note);
                }
            }
            hand = 1 - hand;
        }
        return true;
    }

    // 6K 放不下四轮。孤立四轮可借前一个非多押动作的一根空闲手指，
    // 如 [KJ][ASDF] → [LKJ][SDF]。连续四轮均分成二、三轮，保持换手次数的奇偶性。
    private static bool FitSixKeys(List<PulseSlot> slots)
    {
        if (!slots.Exists(s => s.Count > 3)) return true;
        var fitted = new List<PulseSlot>(slots.Count);
        for (var i = 0; i < slots.Count;)
        {
            var current = slots[i++];
            if (current.Count <= 3)
            {
                fitted.Add(current);
                continue;
            }

            var run = 1;
            while (i < slots.Count && slots[i].Count == 4) { run++; i++; }
            if (run == 1)
            {
                if (fitted.Count == 0) return false;
                var prev = fitted[fitted.Count - 1];
                if (prev.Chord || prev.Count >= 3) return false;
                fitted[fitted.Count - 1] = prev with { Count = prev.Count + 1 };
                fitted.Add(new PulseSlot(current.Start + 1, 3, false));
                continue;
            }

            var hits = run * 4;
            var groups = (hits + 2) / 3;
            if (groups % 2 != run % 2) groups++;
            for (var j = 0; j < groups; j++)
            {
                var offset = (int)((long)hits * j / groups);
                var end = (int)((long)hits * (j + 1) / groups);
                fitted.Add(new PulseSlot(current.Start + offset, end - offset, false));
            }
        }
        slots.Clear();
        slots.AddRange(fitted);
        return true;
    }

    private static bool IsRisingRoll(IReadOnlyList<TileHit> hits, int start)
    {
        var a = hits[start];
        var b = hits[start + 1];
        var c = hits[start + 2];
        return b.Angle > 0 && b.Angle <= 30 + AngleTolerance && Math.Abs(c.Angle - 2 * b.Angle) <= AngleTolerance
            && MatchesInterval(c.Time - b.Time, 2 * (b.Time - a.Time));
    }
}
