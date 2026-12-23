using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 一次按键在原谱中的范围。单砖多押重复取同一块（步长 0），普通双押取相邻两块，
/// 同手三押在四键分手时只取首尾。每次排键共用原始砖块，不为每个音符分配列表。
/// </summary>
internal readonly record struct PressGroup(IReadOnlyList<TileHit> Tiles, int Start, int Count = 1, int Stride = 0)
{
    public TileHit this[int i] => Tiles[Start + i * Stride];
}

/// <summary>先按时间分组，再可选地调整 4K 强弱拍，最后映射惯用手和手区键位。</summary>
public static partial class NotePlanner
{
    /// <summary>比较时间时的容差，避免浮点误差把正好卡在门槛上的间隔判错。</summary>
    private const double Epsilon = 1e-6;

    /// <summary>
    /// 比较转角时的容差（度）。复现（用户截图）：游戏里方向存成单精度浮点，30° 读出来是 30.000004° 或 29.999996°，
    /// 卡在 30° 的门槛上时有的双押合上、有的合不上。谱师用的转角都是整数度，0.1° 足够吸收误差又不会把 31° 算进来。
    /// </summary>
    private const double AngleTolerance = 0.1;

    /// <summary>谱面为多押加速画的：相隔换算到关卡起始 BPM 的转角不超过它（度），即不超过 1/12 拍（见 FingeringOptions.ChordCloseGap）。</summary>
    private const double SpedUpChordAngle = 15;

    /// <param name="tiles">需要按键的砖块，按时间排好。</param>
    public static List<PlannedNote> Plan(IReadOnlyList<TileHit> tiles, FingeringOptions options) =>
        Plan(tiles, options, null);

    public static List<PlannedNote> Plan(IReadOnlyList<TileHit> tiles, FingeringOptions options, FingeringRhythm? rhythm)
    {
        if (options.Classic != null) return ClassicPlans.Plan(tiles, options);
        var notes = PlanByRole(tiles, options, rhythm);
        var layout = KeyLayout.Of(options.Keys);
        if (!options.LeftHanded && !options.Roles.Swapped(layout, 0) && !options.Roles.Swapped(layout, 1)) return notes;

        // 分手和轮指都已完成，此时交换主辅键不影响之后的节奏。
        var map = new int[layout.Count];
        for (var i = 0; i < map.Length; i++)
            map[i] = options.Roles.MapLane(layout, options.LeftHanded ? layout.Mirror(i) : i);
        Remap(notes, map);
        return notes;
    }

    // 先决定单点、轮指、双押的分组和衔接。扩展到 6K / 8K 时仍在同一套逻辑编号上工作。
    private static List<PlannedNote> PlanByRole(IReadOnlyList<TileHit> tiles, FingeringOptions options, FingeringRhythm? rhythm)
    {
        if (!KeyLayout.IsMode(options.Keys))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Keys, "键数只能是 4、6、8。");
        }

        if (options.Keys > Lanes.Count)
            return PlanManyKeys(tiles, options, rhythm, KeyLayout.Of(options.Keys));

        var moments = GroupMoments(tiles, options);
        // 默认沿用整手映射，无需保存或重新扫描动作。
        var steps = options.Fingers4.Overrides == 0 ? null : new FourKeyStep[moments.Count];
        var notes = PlanTimeGroups(moments, options, rhythm?.IncomingAxes, steps: steps);
        if (options.Accent is AccentStrength.Regular or AccentStrength.High && notes.Count >= 2)
        {
            var accent = BeatAccent.Apply(moments, notes, options, rhythm);
            if (steps != null) UpdateAccentedSteps(steps, notes, options, accent);
        }
        if (steps != null) ApplyFourKeyFingering(steps, notes, options);
        return notes;
    }

    // 此时音符都属于本次排键，尚未返回或缓存。暂存一组同时按下的键，避免对调时覆盖长按，
    // 也无需为每个音符再建一份 PlannedNote 和有序字典。
    private static void Remap(List<PlannedNote> notes, int[] map)
    {
        var lanes = new int[map.Length];
        var holds = new double[map.Length];
        foreach (var note in notes)
        {
            var count = 0;
            var changed = false;
            for (var i = 0; i < map.Length && count < note.Lanes.Count; i++)
            {
                if (!note.Lanes.TryGetValue(i, out var hold)) continue;
                changed |= map[i] != i;
                lanes[count] = map[i];
                holds[count++] = hold;
            }

            if (!changed) continue;
            note.Lanes.Clear();
            for (var i = 0; i < count; i++) note.Lanes[lanes[i]] = holds[i];
        }
    }

    // 先找到整串，再判断能否合押。不能从四连及更长的轮指中截取前三砖。
    private static List<PressGroup> GroupMoments(IReadOnlyList<TileHit> tiles, FingeringOptions options,
        HashSet<int>? compactTriples = null)
    {
        // 只记录这串的首尾下标。旧实现先给每块普通砖分配一份分组，再复制成一次按键。
        var moments = new List<PressGroup>(tiles.Count);
        for (var start = 0; start < tiles.Count;)
        {
            var first = tiles[start];
            var end = start + 1;
            if (!first.Multitap && first.Taps <= 1)
            {
                while (end < tiles.Count)
                {
                    var tile = tiles[end];
                    if (tile.Multitap || tile.Taps > 1 || !SamePress(tiles[end - 1], tile, options)) break;
                    end++;
                }
            }

            var count = end - start;
            if (count == 1)
            {
                // 双押砖单独成组。四键分手时最多展开成四份，多键的其余按键由 AddExtraLanes 补。
                var presses = Math.Min(Lanes.Count, Presses(first));
                moments.Add(new PressGroup(tiles, start, presses));
            }
            else if (count == 2)
                moments.Add(new PressGroup(tiles, start, 2, 1));
            else if (count == 3 && compactTriples != null && IsCompactTriple(tiles, start, options.LevelBeat))
            {
                // 四键分手器用首尾两砖代表一次同手动作，保留完整覆盖范围。
                compactTriples.Add(first.TileIndex);
                moments.Add(new PressGroup(tiles, start, 2, 2));
            }
            else
            {
                for (var i = start; i < end; i++) moments.Add(new PressGroup(tiles, i));
            }
            start = end;
        }
        return moments;
    }

    /// <summary>这块砖要按几下（至少 1）。</summary>
    private static int Presses(TileHit tile) => Math.Max(1, tile.Taps);

    /// <summary>有转角时统一使用谱面加速判定。读不到转角时，时间分组先找完整快串，再只合并孤立的一对。</summary>
    private static bool SamePress(TileHit previous, TileHit tile, FingeringOptions o)
    {
        var gap = tile.Time - previous.Time;
        if (!double.IsNaN(tile.Angle)) return ChordLink(tile.Angle, gap, o);
        return gap < o.ChordWindow;
    }

    /// <summary>
    /// 有转角时，相邻两块（转过 angle 度、相隔 gap 秒）是不是同一下：转角小，而且挨得很近（ChordCloseGap），
    /// 或者是谱面为此加速画的（相隔不超过关卡起始 BPM 的 1/12 拍）、又不超过 ChordMaxGap。
    /// 不加速的小转角是在画节奏（160 BPM 下 22.5° 是 32 分音符），隔开 35 ms 以上就是连打（2026-11-30 fallingCB 反馈）。
    /// 不知道关卡起始 BPM（LevelBeat 是 NaN）时不看加速，照旧到 ChordMaxGap 为止都合。
    /// </summary>
    private static bool ChordLink(double angle, double gap, FingeringOptions o)
    {
        var spedUp = !(o.LevelBeat > 0) || 180 * gap / o.LevelBeat <= SpedUpChordAngle + AngleTolerance;
        return angle <= o.ChordAngle + AngleTolerance && gap <= o.ChordMaxGap + Epsilon && (gap <= o.ChordCloseGap + Epsilon || spedUp);
    }

    private static PlannedNote BuildChord(PressGroup moment, int hand, int extraLane, int offset)
    {
        var first = moment[0];
        var note = new PlannedNote(first.TileIndex, first.Time) { LastTileIndex = moment[moment.Count - 1].TileIndex };
        for (var k = 0; k < moment.Count; k++)
        {
            var index = k < 2 ? Lanes.IndexLane(hand) : extraLane;
            var lane = k % 2 == 0 ? index : Lanes.Partner(index);
            note.Lanes[lane + offset] = moment[k].HoldSeconds;
        }
        return note;
    }
}
