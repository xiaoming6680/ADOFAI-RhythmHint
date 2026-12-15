using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

public static partial class NotePlanner
{
    /// <summary>往前看多少个音符找还按着的长按（长按可以跨很多下）。</summary>
    private const int HoldLookBack = 64;

    // 仅检查按用户的多押转角和间隔设置切出的完整近邻组。阈值以谱面秒计，
    // 容差覆盖编辑器序列化时两端各自的微秒取整误差。
    private const double TripleSpan = .030;
    private const double TripleGapRatio = 1.35;

    private static bool IsCompactTriple(List<TileHit> group)
    {
        if (group.Count != 3) return false;
        for (var i = 0; i < group.Count; i++)
        {
            var hit = group[i];
            if (hit.HoldSeconds != 0 || hit.Multitap || hit.Taps != 1) return false;
            if (i > 0 && !(hit.Angle > 0 && hit.Angle <= 30 + AngleTolerance)) return false;
        }

        var a = group[1].Time - group[0].Time;
        var b = group[2].Time - group[1].Time;
        return a > 0 && b > 0 && a + b <= TripleSpan + 2 * Epsilon
            && Math.Max(a, b) <= TripleGapRatio * Math.Min(a, b) + 2 * Epsilon;
    }

    /// <summary>多键模式保留完整的同手三押并展开快串，不套用 4K 强弱拍。</summary>
    private static List<PlannedNote> PlanManyKeys(IReadOnlyList<TileHit> tiles, FingeringOptions o, FingeringRhythm? rhythm, KeyLayout layout)
    {
        var compactTriples = new HashSet<int>();
        var moments = GroupMoments(tiles, o, compactTriples);
        var tileOf = new Dictionary<int, TileHit>();
        foreach (var tile in tiles)
        {
            tileOf[tile.TileIndex] = tile;
        }

        var notes = PlanTimeGroups(moments, o, rhythm?.IncomingAxes, compactTriples)
            .ConvertAll(note => Widen(note, tileOf, layout, compactTriples.Contains(note.TileIndex)));
        if (o.UseRoll)
        {
            AssignRolls(notes, layout, o);

            if (compactTriples.Count >= 2)
                notes = AlignTriplePhrases(notes, tiles, compactTriples, layout, o);

            ApplyPulseRolls(notes, tiles, layout, o);
        }

        return notes;
    }

    /// <summary>4K 的音符换到多键：同一只手、同一根手指；双押砖要按的下数超过 4 时从两只手的食指往外补。</summary>
    private static PlannedNote Widen(PlannedNote note, Dictionary<int, TileHit> tileOf, KeyLayout layout, bool compactTriple)
    {
        var wide = new PlannedNote(note.TileIndex, note.Time) { LastTileIndex = note.LastTileIndex };
        foreach (var kv in note.Lanes)
        {
            wide.Lanes[layout.FromLayout(KeyLayout.Four, kv.Key)] = kv.Value;
        }

        if (compactTriple)
        {
            var hand = Lanes.HandOf(note.Lanes.Keys.First());
            wide.Lanes[layout.Lane(hand, 2)] = 0;
        }
        else if (note.Lanes.Count == Lanes.Count && note.TileIndex == note.LastTileIndex
            && tileOf.TryGetValue(note.TileIndex, out var tile) && Presses(tile) > Lanes.Count)
        {
            var want = Math.Min(Presses(tile), layout.Count);
            for (var finger = 0; wide.Lanes.Count < want && finger < layout.FingersPerHand; finger++)
            {
                for (var hand = 1; hand >= 0 && wide.Lanes.Count < want; hand--)
                {
                    var lane = layout.Lane(hand, finger);
                    if (!wide.Lanes.ContainsKey(lane))
                    {
                        wide.Lanes[lane] = tile.HoldSeconds;
                    }
                }
            }
        }

        return wide;
    }

    // 三种键数要在读谱阶段比较。用低 8 位保存实际占用的轨道，试每个起手时仅改掩码，
    // 不为每个候选创建音符、枚举器和临时字典。选定后才写入最终轨道。
    private static void AssignRolls(List<PlannedNote> notes, KeyLayout layout, FingeringOptions o)
    {
        var masks = new int[notes.Count];
        var singles = new int[notes.Count];
        var holds = new double[notes.Count];
        for (var i = 0; i < notes.Count; i++)
        {
            var lanes = notes[i].Lanes;
            for (int lane = 0, left = lanes.Count; lane < layout.Count && left > 0; lane++)
            {
                if (!lanes.TryGetValue(lane, out var hold)) continue;
                left--;
                masks[i] |= 1 << lane;
                if (lanes.Count == 1)
                {
                    singles[i] = lane;
                    holds[i] = hold;
                }
            }
        }

        // 和原先相同，先左手再右手。只有相邻、同手、无长按的单点能合并成一串。
        for (int hand = 0; hand < 2; hand++)
        {
            bool Plain(int i) => notes[i].Lanes.Count == 1 && holds[i] <= 0 && layout.HandOf(singles[i]) == hand;
            for (int first = 0; first < notes.Count; first++)
            {
                if (!Plain(first)) continue;
                var last = first;
                while (last + 1 < notes.Count && Plain(last + 1)
                    && notes[last + 1].Time - notes[last].Time <= (o.ResetWindow / 2) + Epsilon) last++;
                if (last > first) AssignRoll(first, last, hand);
                first = last;
            }
        }

        void AssignRoll(int first, int last, int hand)
        {
            int fingers = layout.FingersPerHand;
            var from = Math.Max(0, first - 2);
            var to = Math.Min(notes.Count - 1, last + 2);

            int Lane(int i, int offset)
            {
                var step = (i - first + offset) % fingers;
                return layout.Lane(hand, o.OuterRoll ? fingers - 1 - step : step);
            }

            // 同轨或相邻轨的位集合。孤立要求前后两边的最近轨道都至少相距两轨。
            (int Lone, int Jacks) Cost()
            {
                int lone = 0, jacks = 0;
                for (var i = from; i <= to; i++)
                {
                    var adjacent = masks[i] | (masks[i] << 1) | (masks[i] >> 1);
                    if (i > 0 && i + 1 < notes.Count && notes[i].Time - notes[i - 1].Time <= LayoutStats.DefaultLinkGap
                        && notes[i + 1].Time - notes[i].Time <= LayoutStats.DefaultLinkGap
                        && (adjacent & (masks[i - 1] | masks[i + 1])) == 0) lone++;
                    for (var j = i - 1; j >= Math.Max(0, i - 2); j--)
                        if (notes[i].Time - notes[j].Time < o.JackWindow - Epsilon && (masks[i] & masks[j]) != 0) jacks++;
                }
                return (lone, jacks);
            }

            bool HitsHold(int offset)
            {
                for (var i = first; i <= last; i++)
                {
                    var lane = Lane(i, offset);
                    for (var j = i - 1; j >= 0 && i - j <= HoldLookBack; j--)
                    {
                        if ((masks[j] & (1 << lane)) == 0) continue;
                        var hold = notes[j].IsChord ? notes[j].Lanes[lane] : holds[j];
                        if (notes[j].Time + hold > notes[i].Time - Epsilon) return true;
                    }
                }
                return false;
            }

            var baseline = Cost();
            var preferred = o.OuterRoll ? (fingers - ((last - first + 1) % fingers)) % fingers : 0;
            var best = -1;
            var bestCost = baseline;
            // 平局先取偏好的起手，其余按原来的编号顺序。
            for (int k = -1; k < fingers; k++)
            {
                if (k == preferred) continue;
                var offset = k < 0 ? preferred : k;
                for (int i = first; i <= last; i++) masks[i] = 1 << Lane(i, offset);
                var cost = Cost();
                if (cost.Lone > baseline.Lone || cost.Jacks > baseline.Jacks ||
                    (best >= 0 && cost.CompareTo(bestCost) >= 0) || HitsHold(offset)) continue;
                best = offset;
                bestCost = cost;
                if (cost == (0, 0)) break;
            }

            for (int i = first; i <= last; i++)
            {
                var lane = best < 0 ? singles[i] : Lane(i, best);
                masks[i] = 1 << lane;
                if (singles[i] == lane) continue;
                notes[i].Lanes.Clear();
                notes[i].Lanes[lane] = holds[i];
                singles[i] = lane;
            }
        }
    }
}
