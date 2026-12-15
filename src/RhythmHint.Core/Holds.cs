using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>一条正在按住的长按。</summary>
/// <param name="Note">所属音符。</param>
/// <param name="Lane">轨道。</param>
/// <param name="Remaining">还要按住多久，秒。</param>
/// <param name="Progress">已经按住的比例，0..1。</param>
public readonly record struct ActiveHold(PlannedNote Note, int Lane, double Remaining, double Progress);

/// <summary>找出已经按下、还没松开的长按，用来画按住中的动画（长条被逐渐吃掉、轨道持续发亮）。</summary>
public static class Holds
{
    /// <summary>只往回找这么多秒以内按下的音符，更早的长按不可能还没结束。</summary>
    public const double MaxHoldSeconds = 30;

    /// <param name="notes">全部音符，按时间排好。</param>
    /// <param name="nextNote">第一个还没按到的音符下标；它之前的音符都已按下。</param>
    /// <param name="now">当前时间，秒。</param>
    public static List<ActiveHold> Active(IReadOnlyList<PlannedNote> notes, int nextNote, double now)
    {
        var result = new List<ActiveHold>();
        Active(notes, nextNote, now, new DictionaryLanes(notes), result);
        return result;
    }

    /// <summary>
    /// 同上，结果放进 into（先清空），轨道和长按时长从 lanes 取：打歌时每帧都要算，复用列表、按下标读数组，不在每帧新建列表、
    /// 不遍历 SortedDictionary（它的枚举器每次都在里面新建一个栈），2026-12-14 验收。
    /// </summary>
    public static void Active(IReadOnlyList<PlannedNote> notes, int nextNote, double now, INoteLanes lanes, List<ActiveHold> into)
    {
        into.Clear();
        for (var i = Math.Min(nextNote, notes.Count) - 1; i >= 0; i--)
        {
            var note = notes[i];
            if (now - note.Time > MaxHoldSeconds)
            {
                break;
            }

            Append(note, i, now, lanes, into);
        }
    }

    internal static void Append(PlannedNote note, int i, double now, INoteLanes lanes, List<ActiveHold> into)
    {
        var count = lanes.LanesOf(i, out var lane, out var hold);
        for (var k = 0; k < count; k++)
        {
            var end = note.Time + hold[k];
            if (hold[k] > 0 && now < end)
            {
                var progress = Math.Max(0, Math.Min(1, (now - note.Time) / hold[k]));
                into.Add(new ActiveHold(note, lane[k], end - now, progress));
            }
        }
    }

    /// <summary>直接读每个音符的 <see cref="PlannedNote.Lanes"/>（会分配，只给不在乎的地方用）。</summary>
    private sealed class DictionaryLanes : INoteLanes
    {
        private readonly IReadOnlyList<PlannedNote> _notes;
        private int[] _lane = Array.Empty<int>();
        private double[] _hold = Array.Empty<double>();

        public DictionaryLanes(IReadOnlyList<PlannedNote> notes) => _notes = notes;

        public int LanesOf(int index, out int[] lanes, out double[] holds)
        {
            var map = _notes[index].Lanes;
            if (_lane.Length < map.Count)
            {
                _lane = new int[map.Count];
                _hold = new double[map.Count];
            }

            var k = 0;
            foreach (var kv in map)
            {
                _lane[k] = kv.Key;
                _hold[k] = kv.Value;
                k++;
            }

            lanes = _lane;
            holds = _hold;
            return k;
        }
    }
}

/// <summary>按音符下标取它的轨道和各自的长按时长（轨道从小到大），给每帧都要读的地方用数组代替 SortedDictionary。</summary>
public interface INoteLanes
{
    /// <summary>第 index 个音符有几条轨道；lanes、holds 的前这么多项是轨道和长按时长（数组可能更长，后面的不算）。</summary>
    int LanesOf(int index, out int[] lanes, out double[] holds);
}
